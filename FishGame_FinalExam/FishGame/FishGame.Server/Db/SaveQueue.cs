using System;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // 판 결과 저장 큐
    // 틱(33ms)에서 DB를 기다리면 그동안 판 전체가 멈춤 -> 틱은 넣기만 하고, 작업자 하나가 꺼내서 저장
    // 흐름: Enqueue(넣고 바로 돌아감) -> RunAsync가 하나씩 꺼냄 -> GameRepository.SaveAsync -> 실패면 2초 뒤 다시 (3번까지)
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

                        // TODO: 10단계 MongoDB 판 로그 (gid로 이음, 실패해도 그 함수 안에서 다 잡기)
                        // TODO: 11단계 Redis 랭킹 갱신 (MySQL 저장 뒤에)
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
    }
}