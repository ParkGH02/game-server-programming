using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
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

            // 접속 받는 곳: 기본은 이 PC(127.0.0.1)만. --public 이면 모든 네트워크(0.0.0.0)
            // 모든 네트워크로 열어 두면 인터넷의 스캐너도 들어옴 (12-07에 실제로 35.210.103.88에서 이상한 패킷이 옴)
            if (args.Contains("--public"))
            {
                GameServer.ListenAddress = IPAddress.Any;
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[설정] 접속 받는 곳 : 모든 네트워크 (--public). 방화벽 확인할 것");
                Console.ResetColor();
            }
            else
            {
                Console.WriteLine("[설정] 접속 받는 곳 : 이 PC만 (127.0.0.1). 다른 PC에서 접속하려면 --public");
            }

            var server = new GameServer();

            // Ctrl+C도 quit처럼 안전하게 끄기 (바로 꺼지지 않게 막고 종료 정리 시작)
            // 창의 X 버튼으로 닫으면 이걸 못 함 -> quit이나 Ctrl+C로 끄기
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                _ = server.ShutdownAsync();
            };

            // 포트를 이미 누가 쓰고 있으면(서버가 이미 켜져 있음) 긴 예외 대신 한 줄로 알려 주고 끝냄
            try
            {
                await server.StartAsync();
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"[오류] 포트 {GameServer.TCP_PORT}(TCP) 또는 {UdpServer.UDP_PORT}(UDP)를 이미 쓰는 중 : 서버가 이미 켜져 있나? 그 창을 quit으로 끄고 다시 켜기");
                Console.ResetColor();
            }
        }
    }
}