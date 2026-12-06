using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MongoDB.Driver;
using System.Collections.Generic;

namespace FishGame.Server
{
    // 판 결과 저장 큐
    // 틱(33ms)에서 DB를 기다리면 그동안 판 전체가 멈춤 -> 틱은 넣기만 하고, 작업자 하나가 꺼내서 저장
    // 흐름: Enqueue(넣고 바로 돌아감) -> RunAsync가 하나씩 꺼냄 -> GameRepository.SaveAsync -> 실패면 2초 뒤 다시 (3번까지)
    //       MySQL 저장이 된 뒤에 MongoDB 판 로그 (gid로 이음)
    public class SaveQueue
    {
        private const int MAX_TRY = 3;
        private const int RETRY_DELAY_MS = 2000;

        // 꺼낼 게 생길 때까지 await로 기다릴 수 있는 큐 (비어 있으면 작업자가 CPU를 안 씀)
        private readonly Channel<GameRecord> _channel = Channel.CreateUnbounded<GameRecord>();

        private int _pending;   // 아직 저장 안 된 판 수

        public int Pending => Volatile.Read(ref _pending);

        // 판 결과 넣기 (틱 스레드에서 불림, 기다리지 않음)
        public void Enqueue(GameRecord game)
        {
            Interlocked.Increment(ref _pending);
            _channel.Writer.TryWrite(game);
        }

        // 작업자 (서버 시작 때 한 번 띄움)
        // 예외가 밖으로 새면 작업자가 조용히 죽고 그 뒤로 아무것도 저장이 안 됨 -> 안에서 다 잡음
        public async Task RunAsync()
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

                if (!ok)
                {
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"[저장 실패] {game.RoomId}번 방 판을 끝내 저장하지 못함");
                    Console.ResetColor();
                }

                Interlocked.Decrement(ref _pending);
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