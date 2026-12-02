using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using FishGame.Server;
using Newtonsoft.Json;

namespace FishGame.TestClient
{
    // 콘솔 테스트 클라이언트
    // 흐름: 접속 -> 로그인 입력 -> 받은 패킷 출력 + 키 눌러서 패킷 보내기
    internal class Program
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int SERVER_PORT = 7777;

        private static Socket _socket = null!;

        // 로그인 성공하면 서버가 알려 준 내 정보
        private static int _myId = 0;
        private static string _myNickname = "";

        // 들어가 있는 방 번호 (0이면 방 없음)
        private static int _myRoomId = 0;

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

            // 3. 로그인
            Console.Write("아이디 : ");
            string id = Console.ReadLine() ?? "";
            Console.Write("비밀번호 : ");
            string pw = Console.ReadLine() ?? "";

            await PacketHelper.SendAsync(_socket, new LoginPacket { LoginId = id, Password = pw });

            // 4. 키 입력
            Console.WriteLine("M : 매칭 요청 / L : 로그인 다시 보내기 / Q : 종료");
            while (true)
            {
                ConsoleKey key = Console.ReadKey(true).Key;

                if (key == ConsoleKey.Q) break;

                if (key == ConsoleKey.M)
                {
                    await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.MATCH_REQ });
                    Console.WriteLine("[보냄] MATCH_REQ");
                }
                else if (key == ConsoleKey.L)
                {
                    await PacketHelper.SendAsync(_socket, new LoginPacket { LoginId = id, Password = pw });
                    Console.WriteLine("[보냄] LOGIN (다시)");
                }
            }

            // 5. 종료: 종료 신호 보내고 닫기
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

                    HandlePacket(json);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[클라] 수신 오류 : {ex.Message}");
            }

            Console.WriteLine("[클라] 서버와 연결이 끊겼습니다.");
        }

        // 받은 패킷 종류별로 출력
        private static void HandlePacket(string json)
        {
            PacketBase? head = JsonConvert.DeserializeObject<PacketBase>(json);
            int type = head?.Type ?? 0;

            switch (type)
            {
                case PacketType.LOGIN_RES:
                    LoginResPacket? res = JsonConvert.DeserializeObject<LoginResPacket>(json);
                    if (res != null && res.Result)
                    {
                        _myId = res.PlayerId;
                        _myNickname = res.Nickname ?? "";
                        Console.WriteLine($"[로그인] 성공 : {_myNickname} (내 번호 {_myId})");
                    }
                    else
                    {
                        Console.WriteLine($"[로그인] 실패 : {res?.Code}");
                    }
                    break;

                case PacketType.MATCH_RES:
                    ResponsePacket? matchRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (matchRes != null && matchRes.Result)
                    {
                        Console.WriteLine("[매칭] 요청 접수 : 사람 기다리는 중...");
                    }
                    else
                    {
                        Console.WriteLine($"[매칭] 실패 : {matchRes?.Code}");
                    }
                    break;

                case PacketType.MATCHED:
                    MatchedPacket? matched = JsonConvert.DeserializeObject<MatchedPacket>(json);
                    if (matched == null) break;

                    _myRoomId = matched.RoomId;
                    Console.WriteLine($"[방] {matched.RoomId}번 방 입장 : {MemberText(matched.Members)}");
                    break;

                case PacketType.ROOM_JOIN:
                    RoomMemberPacket? joined = JsonConvert.DeserializeObject<RoomMemberPacket>(json);
                    Console.WriteLine($"[방] {joined?.Nickname} 들어옴 (번호 {joined?.PlayerId})");
                    break;

                case PacketType.ROOM_LEAVE:
                    RoomMemberPacket? left = JsonConvert.DeserializeObject<RoomMemberPacket>(json);
                    Console.WriteLine($"[방] {left?.Nickname} 나감 (번호 {left?.PlayerId})");
                    break;

                case PacketType.GAME_START:
                    GameStartPacket? start = JsonConvert.DeserializeObject<GameStartPacket>(json);
                    if (start == null) break;

                    if (start.Wait > 0)
                    {
                        Console.WriteLine($"[판] {start.Wait}초 뒤 시작 | 제한 {start.Remain}초");
                    }
                    else
                    {
                        Console.WriteLine($"[판] 진행 중에 들어옴 | 남은 시간 {start.Remain}초");
                    }
                    break;

                case PacketType.GAME_END:
                    GameEndPacket? end = JsonConvert.DeserializeObject<GameEndPacket>(json);
                    if (end == null) break;

                    _myRoomId = 0;
                    Console.WriteLine($"[판] 끝 ({end.Reason}) | 1등 {end.Winner} {end.Score}점");
                    Console.WriteLine(BoardText(end.Board));
                    Console.WriteLine("M을 누르면 다시 매칭");
                    break;

                default:
                    Console.WriteLine($"[받음] Type {type} : {json}");
                    break;
            }
        }

        // "1,fish1|2,fish2" -> "fish1(1), fish2(2)"
        private static string MemberText(string members)
        {
            string text = "";

            foreach (string one in members.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 2) continue;

                if (text.Length > 0) text += ", ";
                text += $"{parts[1]}({parts[0]})";
            }

            return text;
        }

        // "1,fish1,0|2,fish2,0" -> 한 줄에 한 명씩 "  1등 fish1 0점"
        private static string BoardText(string board)
        {
            string text = "";

            foreach (string one in board.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 3) continue;

                if (text.Length > 0) text += "\n";
                text += $"  {parts[0]}등 {parts[1]} {parts[2]}점";
            }

            return text;
        }
    }
}