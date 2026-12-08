using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MongoDB.Driver;
using MySqlConnector;
using Newtonsoft.Json;

namespace FishGame.Server
{
    // 판 결과 저장 큐
    // 틱(33ms)에서 DB를 기다리면 그동안 판 전체가 멈춤 -> 틱은 넣기만 하고, 작업자 하나가 꺼내서 저장
    // 흐름: Enqueue(넣고 바로 돌아감) -> RunAsync가 하나씩 꺼냄 -> GameRepository.SaveAsync -> 실패면 2초 뒤 다시 (3번까지)
    //       MySQL 저장이 된 뒤에 MongoDB 판 로그 (gid로 이음), Redis 랭킹
    // 3번 다 실패하면 파일(failed_games.jsonl, 한 줄에 판 하나)에 남겨 둠 -> MySQL이 살아나면 다시 큐에 넣음 (데드 레터)
    //   서버 시작 때 한 번 + 30초마다 확인. 서버를 껐다 켜도 파일은 남아 있어서 안 잃어버림
    public class SaveQueue
    {
        private const int MAX_TRY = 3;
        private const int RETRY_DELAY_MS = 2000;
        private const string FAILED_FILE = "failed_games.jsonl";
        private const int FILE_RETRY_SECONDS = 30;

        // 꺼낼 게 생길 때까지 await로 기다릴 수 있는 큐 (비어 있으면 작업자가 CPU를 안 씀)
        private readonly Channel<GameRecord> _channel = Channel.CreateUnbounded<GameRecord>();

        private int _pending;   // 아직 저장 안 된 판 수
        private Task _worker = Task.CompletedTask;
        private readonly object _fileLock = new();   // 파일 쓰기(작업자)와 읽고 지우기(다시 넣기)가 겹치지 않게
        private volatile bool _closing = false;

        public int Pending => Volatile.Read(ref _pending);

        // 실행 폴더(bin\Debug\net8.0)에 생김. bin은 GitHub에 안 올라감
        private static string FailedPath => Path.Combine(AppContext.BaseDirectory, FAILED_FILE);

        // 파일에 남아 있는 판 수
        public int FileCount
        {
            get
            {
                lock (_fileLock)
                {
                    return File.Exists(FailedPath) ? File.ReadAllLines(FailedPath).Length : 0;
                }
            }
        }

        // 작업자 + 파일 다시 넣기 띄우기 (서버 시작 때 한 번)
        public void Start()
        {
            _worker = RunAsync();
            _ = RetryFileLoopAsync();
        }

        // 판 결과 넣기 (틱 스레드에서 불림, 기다리지 않음)
        // 서버를 끄는 중이라 큐가 닫혔으면 바로 파일로
        public void Enqueue(GameRecord game)
        {
            Interlocked.Increment(ref _pending);

            if (!_channel.Writer.TryWrite(game))
            {
                Interlocked.Decrement(ref _pending);
                SaveToFile(game, "큐가 닫힘");
            }
        }

        // 서버 끌 때: 더 안 받고 -> 남은 판을 다 저장할 때까지 기다림 (실패한 판은 파일로)
        public async Task CompleteAsync()
        {
            _closing = true;
            _channel.Writer.TryComplete();
            await _worker;
        }

        // 작업자
        // 예외가 밖으로 새면 작업자가 조용히 죽고 그 뒤로 아무것도 저장이 안 됨 -> 안에서 다 잡음
        private async Task RunAsync()
        {
            await foreach (GameRecord game in _channel.Reader.ReadAllAsync())
            {
                bool ok = false;

                for (int attempt = 1; attempt <= MAX_TRY && !ok; attempt++)
                {
                    try
                    {
                        int gid = await GameRepository.SaveAsync(game);
                        ok = true;

                        Console.ForegroundColor = ConsoleColor.Green;
                        Console.WriteLine($"[저장] {game.RoomId}번 방 판 -> games.gid {gid} ({game.Entries.Count}명)");
                        Console.ResetColor();

                        // MySQL 저장 뒤에 판 로그 (실패해도 이 함수 안에서 다 잡음)
                        await SaveLogAsync(game, gid);

                        // MySQL 저장 뒤에 Redis 랭킹 (실패해도 이 함수 안에서 다 잡음)
                        await UpdateRankingAsync(game);
                    }
                    catch (Exception ex)
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine($"[저장] {game.RoomId}번 방 판 실패 ({attempt}/{MAX_TRY}) : {ex.Message}");
                        Console.ResetColor();

                        if (attempt < MAX_TRY) await Task.Delay(RETRY_DELAY_MS);
                    }
                }

                // 3번 다 실패 -> 버리지 않고 파일에
                if (!ok) SaveToFile(game, $"{MAX_TRY}번 실패");

                Interlocked.Decrement(ref _pending);
            }
        }

        // 파일 끝에 한 줄 (판 하나 = JSON 한 줄)
        private void SaveToFile(GameRecord game, string why)
        {
            try
            {
                lock (_fileLock)
                {
                    File.AppendAllText(FailedPath, JsonConvert.SerializeObject(game) + Environment.NewLine);
                }

                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[저장 실패] {game.RoomId}번 방 판 ({why}) -> 파일에 남김 ({FAILED_FILE}). MySQL이 살아나면 다시 넣음");
                Console.ResetColor();
            }
            catch (IOException ex)
            {
                // 파일도 못 쓰면 정말 잃어버림 (디스크 꽉 참 등)
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[저장 실패] {game.RoomId}번 방 판을 파일에도 못 남김 : {ex.Message}");
                Console.ResetColor();
            }
        }

        // 시작 때 한 번, 그 뒤 30초마다 파일 확인
        private async Task RetryFileLoopAsync()
        {
            while (!_closing)
            {
                await RetryFileAsync();
                await Task.Delay(FILE_RETRY_SECONDS * 1000);
            }
        }

        // 파일에 남은 판 다시 넣기: MySQL이 살아 있을 때만 -> 파일을 읽고 지움 -> 큐에 넣음
        // 다시 실패하면 작업자가 또 파일에 남김 (안 잃어버림)
        private async Task RetryFileAsync()
        {
            if (_closing || !File.Exists(FailedPath)) return;
            if (!await IsMySqlAliveAsync()) return;

            string[] lines;
            try
            {
                lock (_fileLock)
                {
                    lines = File.ReadAllLines(FailedPath);
                    File.Delete(FailedPath);
                }
            }
            catch (IOException ex)
            {
                Console.WriteLine($"[저장] {FAILED_FILE} 못 읽음 : {ex.Message}");
                return;
            }

            int count = 0;
            foreach (string line in lines)
            {
                if (line.Trim().Length == 0) continue;

                try
                {
                    GameRecord? game = JsonConvert.DeserializeObject<GameRecord>(line);
                    if (game == null) continue;

                    Enqueue(game);
                    count++;
                }
                catch (JsonException)
                {
                    Console.WriteLine($"[저장] {FAILED_FILE}의 깨진 줄 하나 건너뜀");
                }
            }

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"[저장] 파일에 남은 판 {count}개 다시 넣음 (MySQL 살아남)");
            Console.ResetColor();
        }

        // MySQL에 붙어 보기 (SELECT 없이 연결만)
        private static async Task<bool> IsMySqlAliveAsync()
        {
            if (Db.ConnectionString.Length == 0) return false;

            try
            {
                await using MySqlConnection conn = await Db.OpenAsync();
                return true;
            }
            catch (MySqlException)
            {
                return false;
            }
        }

        // MongoDB 판 로그 저장
        // 판 결과의 원본은 MySQL. 판 로그는 잃어도 게임, 결과, 전적은 멀쩡 -> 실패해도 로그만 남기고 넘어감
        // 예외는 여기서 다 잡음 (밖으로 새면 위 재시도 루프가 MySQL 저장 실패로 착각하고 같은 판을 또 저장함)
        private static async Task SaveLogAsync(GameRecord game, int gid)
        {
            if (!MongoStore.IsAvailable) return;

            try
            {
                // 1. 인덱스 (시작 때 못 만들었으면 여기서)
                await MongoStore.EnsureIndexesAsync();

                // 2. 판 기록 + gid -> 문서 -> 넣기
                FishLog log = FishLog.From(game, gid);
                await FishLogRepository.InsertAsync(log);

                Console.WriteLine($"[로그] {game.RoomId}번 방 판 -> MongoDB (gid {gid}, 사건 {log.Events.Count}개)");
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                // 같은 gid가 이미 있음 (MySQL 1062와 같은 상황). 이미 저장된 것이니 넘어감
                Console.WriteLine($"[로그] gid {gid} 판 로그는 이미 있음 (11000)");
            }
            catch (Exception ex)
            {
                // MongoDB가 꺼졌거나 끊김. 게임은 그대로
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[로그] MongoDB 저장 실패 (판 결과는 MySQL에 저장됨) : {ex.GetType().Name}");
                Console.ResetColor();
            }
        }

        // Redis 랭킹 갱신
        // 원본은 방금 저장한 MySQL players.best_score. Redis는 빠른 사본
        // 끊겨서 건너뛴 판은 Redis가 다시 붙을 때 MySQL에서 다시 채우면서 맞춰짐
        // 예외는 여기서 다 잡음 (밖으로 새면 위 재시도 루프가 MySQL 저장을 또 함)
        private static async Task UpdateRankingAsync(GameRecord game)
        {
            if (!RedisStore.IsAvailable) return;

            try
            {
                var changed = new List<string>();

                foreach (GameEntry e in game.Entries)
                {
                    // MySQL과 같은 값 (이번 판 죽기 전 최대 점수)
                    if (await RankingCache.UpdateBestAsync(e.Nickname, e.BestScore))
                    {
                        changed.Add($"{e.Nickname} {e.BestScore}점");
                    }
                }

                string text = changed.Count > 0 ? "최고 기록 " + string.Join(", ", changed) : "바뀐 최고 기록 없음";
                Console.WriteLine($"[랭킹] {game.RoomId}번 방 판 -> Redis ({text})");
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[랭킹] Redis 갱신 실패 (판 결과는 MySQL에 저장됨) : {ex.GetType().Name}");
                Console.ResetColor();
            }
        }
    }
}
