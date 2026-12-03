using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FishGame.Server
{
    // 접속한 사람 1명 담당
    // 흐름: RunAsync에서 패킷 받기 반복 -> HandlePacketAsync로 종류별 처리 -> 끊기면 Disconnect
    public class ClientSession
    {
        public int Id { get; }

        // 로그인 정보 (로그인 전에는 비어 있음)
        public bool IsLoggedIn { get; private set; }
        public string LoginId { get; private set; } = "";
        public string Nickname { get; private set; } = "";

        // 들어가 있는 방 (없으면 null). Room이 넣고 뺌
        public Room? Room { get; set; }

        // UDP: UdpServer가 넣고 GameLoop가 씀
        public IPAddress RemoteIp { get; }                          // TCP로 접속한 IP (출처 검사용)
        public IPEndPoint? UdpEndPoint { get; set; }                // HELLO로 등록한 UDP 주소
        public ConcurrentQueue<MoveInput> MoveQueue { get; } = new();

        private readonly Socket _socket;
        private int _closed = 0;   // 1이면 이미 끊음

        public bool IsClosed => _closed == 1;

        public ClientSession(int id, Socket socket)
        {
            Id = id;
            _socket = socket;
            RemoteIp = ((IPEndPoint)socket.RemoteEndPoint!).Address;
        }

        public async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    string? json = await PacketHelper.ReceiveAsync(_socket);
                    if (json == null) break;   // 상대가 끊었거나 이상한 패킷

                    await HandlePacketAsync(json);
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // 클라 창을 그냥 닫는 등 갑자기 끊긴 경우. 정상 퇴장으로 봄
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[오류] 세션 {Id} : {ex.Message}");
            }
            finally
            {
                Disconnect();
            }
        }

        private async Task HandlePacketAsync(string json)
        {
            // Type만 먼저 읽기. JSON이 깨졌거나 Type이 없으면 무시
            PacketBase? head;
            try
            {
                head = JsonConvert.DeserializeObject<PacketBase>(json);
            }
            catch (JsonException)
            {
                Console.WriteLine($"[경고] 세션 {Id} : JSON 형식 오류");
                return;
            }

            int type = head?.Type ?? 0;

            // 로그인 전에는 로그인 패킷만 받음
            if (!IsLoggedIn && type != PacketType.LOGIN)
            {
                Console.WriteLine($"[경고] 세션 {Id} : 로그인 전 패킷 무시 (Type {type})");
                return;
            }

            switch (type)
            {
                case PacketType.LOGIN:
                    await HandleLoginAsync(json);
                    break;

                case PacketType.MATCH_REQ:
                    GameServer.Instance.Matchmaker.Request(this);
                    break;

                case PacketType.DROP_IN:
                    DropInPacket? drop = JsonConvert.DeserializeObject<DropInPacket>(json);
                    GameServer.Instance.Matchmaker.DropIn(this, drop?.TargetNickname ?? "");
                    break;

                default:
                    Console.WriteLine($"[수신] 세션 {Id} : Type {type} (아직 처리 안 함)");
                    break;
            }
        }

        // 로그인 (지금은 가짜: 아이디만 있으면 통과, DB는 9단계에서)
        private async Task HandleLoginAsync(string json)
        {
            LoginPacket? req = JsonConvert.DeserializeObject<LoginPacket>(json);
            var res = new LoginResPacket();

            // 1. 검사
            if (IsLoggedIn)
            {
                res.Code = ResultCode.AlreadyLoggedIn;
            }
            else if (req == null || req.LoginId.Trim().Length == 0)
            {
                res.Code = ResultCode.WrongIdOrPassword;
            }
            else
            {
                // 2. 통과 -> 로그인 상태로
                IsLoggedIn = true;
                LoginId = req.LoginId.Trim();
                Nickname = LoginId;   // 닉네임 설정은 9단계에서. 지금은 아이디를 그대로 씀

                res.Result = true;
                res.Code = ResultCode.Ok;
                res.PlayerId = Id;
                res.Nickname = Nickname;

                Console.WriteLine($"[로그인] 세션 {Id} : {Nickname}");
            }

            // 3. 응답
            await SendAsync(res);
        }

        public async Task SendAsync(object packet)
        {
            if (IsClosed) return;

            try
            {
                await PacketHelper.SendAsync(_socket, packet);
            }
            catch
            {
                Disconnect();
            }
        }

        public void Disconnect()
        {
            // 여러 곳에서 동시에 불려도 한 번만 실행
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
            catch { }   // 이미 끊긴 소켓이면 예외가 나는데 무시
            _socket.Close();

            // 대기열이나 방에 있었으면 빼기
            GameServer.Instance.Matchmaker.Remove(this);
            GameServer.Instance.RemoveSession(Id);

            string who = IsLoggedIn ? Nickname : "로그인 전";
            Console.WriteLine($"[퇴장] 세션 {Id} ({who}) | 현재 {GameServer.Instance.SessionCount}명");
        }
    }
}