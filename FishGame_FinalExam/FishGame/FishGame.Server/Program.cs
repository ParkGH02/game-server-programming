using System;
using System.Threading.Tasks;

namespace FishGame.Server
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== FishGame Server ===");

            // 테스트용 실행 인자: --round 60 이면 판 길이 60초, --goal 50 이면 목표 50점
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (!int.TryParse(args[i + 1], out int value) || value <= 0) continue;

                if (args[i] == "--round")
                {
                    GameLoop.RoundSeconds = value;
                }
                else if (args[i] == "--goal")
                {
                    GameLoop.GoalScore = value;
                }
            }
            Console.WriteLine($"[설정] 판 길이 {GameLoop.RoundSeconds}초 | 목표 {GameLoop.GoalScore}점");

            var server = new GameServer();
            await server.StartAsync();
        }
    }
}