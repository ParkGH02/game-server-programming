using System;
using System.Threading.Tasks;

namespace FishGame.Server
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== FishGame Server ===");

            // 테스트용 실행 인자: --round 30 이면 판 길이 30초
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--round" && int.TryParse(args[i + 1], out int sec) && sec > 0)
                {
                    GameLoop.RoundSeconds = sec;
                }
            }
            Console.WriteLine($"[설정] 판 길이 {GameLoop.RoundSeconds}초");

            var server = new GameServer();
            await server.StartAsync();
        }
    }
}