using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using FishGame.Server;
using Newtonsoft.Json;

namespace FishGame.TestClient
{
    // 콘솔 테스트 클라이언트
    // 1단계: 서버 접속 + 받은 패킷 출력 + 키 눌러서 패킷 보내 보기
    internal class Program
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int SERVER_PORT = 7777;

        private static Socket _socket = null!;

        static async Task Main(string[] args)
        {
            // 1. 접속
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await _socket.ConnectAsync(SERVER_IP, SERVER_PORT);
            }
            catch (SocketException)
            {
                Console.WriteLine("[클라] 서버에 연결할 수 없습니다. 서버를 먼저 켜 주세요.");
                return;
            }
            Console.WriteLine("[클라] 서버 연결됨");

            // 2. 받기는 따로 돌림
            _ = ReceiveLoopAsync();

            // 3. 키 입력
            Console.WriteLine("M : 매칭 요청 보내기 / Q : 종료");
            while (true)
            {
                ConsoleKey key = Console.ReadKey(true).Key;

                if (key == ConsoleKey.Q) break;

                if (key == ConsoleKey.M)
                {
                    await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.MATCH_REQ });
                    Console.WriteLine("[보냄] MATCH_REQ");
                }
            }

            // 4. 종료: 종료 신호 보내고 닫기
            _socket.Shutdown(SocketShutdown.Both);
            _socket.Close();
        }

        private static async Task ReceiveLoopAsync()
        {
            try
            {
                while (true)
                {
                    string? json = await PacketHelper.ReceiveAsync(_socket);
                    if (json == null) break;

                    PacketBase? head = JsonConvert.DeserializeObject<PacketBase>(json);
                    Console.WriteLine($"[받음] Type {head?.Type} : {json}");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[클라] 수신 오류 : {ex.Message}");
            }

            Console.WriteLine("[클라] 서버와 연결이 끊겼습니다.");
        }
    }
}