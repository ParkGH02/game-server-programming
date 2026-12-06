using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using FishGame.Server;
using Newtonsoft.Json;

namespace FishGame.TestClient
{
    // 콘솔 테스트 클라이언트
    // 흐름: 접속 -> 아이디/비번 입력 -> 받은 패킷 출력 + 키 눌러서 패킷 보내기
    // TCP: 가입, 로그인, 닉네임, 전적, 랭킹, 접속 중 목록, 매칭, 난입, 판 시작/끝, 아이템 먹음, 잡아먹기, 부활 / UDP: 이동(MOVE) 보내기, 위치(STATE), 아이템(ITEMS) 받기
    internal class Program
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int SERVER_PORT = 7777;
        private const int SERVER_UDP_PORT = 7778;
        private const int MOVE_COOLDOWN_MS = 100;   // 서버 걸음 간격(3틱, 약 100ms)과 맞춤
        private const int RESPAWN_SECONDS = 5;      // 서버 부활 시간과 맞춤 (안내 문구용)
        private const int UDP_BUFFER_SIZE = 4096;

        private static Socket _socket = null!;
        private static Socket _udp = null!;
        private static IPEndPoint _serverUdp = null!;

        // 로그인 성공하면 서버가 알려 준 내 정보
        private static int _myId = 0;
        private static string _myNickname = "";

        // N으로 입력한 닉네임 (확인이 통과하면 이 값으로 확정을 보냄)
        private static string _pendingNickname = "";

        // 들어가 있는 방 번호 (0이면 방 없음)
        private static int _myRoomId = 0;

        // 이동
        private static int _moveSeq = 0;
        private static DateTime _lastMoveAt = DateTime.MinValue;

        // 번호 -> 닉네임 (STATE에는 번호만 와서). TCP 받기와 UDP 받기가 같이 씀
        private static readonly ConcurrentDictionary<int, string> _names = new();
        private static string _lastStateBody = "";

        // 내 위치, 아이템 좌표 (UDP 받기 스레드만 씀)
        private static int _myX = 0;
        private static int _myY = 0;
        private static readonly List<(int X, int Y)> _items = new();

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

            // UDP 소켓 (포트는 아무거나 받음)
            _serverUdp = new IPEndPoint(IPAddress.Parse(SERVER_IP), SERVER_UDP_PORT);
            _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _udp.Bind(new IPEndPoint(IPAddress.Any, 0));

            // 2. 받기는 따로 돌림 (TCP, UDP 하나씩)
            _ = ReceiveLoopAsync();
            _ = UdpReceiveLoopAsync();

            // 3. 아이디, 비번 입력 (보내는 건 L 로그인 / R 가입)
            Console.Write("아이디 : ");
            string id = Console.ReadLine() ?? "";
            Console.Write("비밀번호 : ");
            string pw = Console.ReadLine() ?? "";

            // 4. 키 입력
            Console.WriteLine("L : 로그인 / R : 가입 / I : 아이디, 비번 다시 입력 / N : 닉네임 정하기");
            Console.WriteLine("M : 매칭 요청 / J : 난입 / H : 내 전적 / T : 랭킹 / O : 접속 중 / WASD : 이동 / Q : 종료");
            while (true)
            {
                ConsoleKey key = Console.ReadKey(true).Key;

                if (key == ConsoleKey.Q) break;

                switch (key)
                {
                    case ConsoleKey.L:
                        await PacketHelper.SendAsync(_socket, new LoginPacket { LoginId = id, Password = pw });
                        Console.WriteLine($"[보냄] LOGIN ({id})");
                        break;

                    case ConsoleKey.R:
                        await PacketHelper.SendAsync(_socket, new RegisterPacket { LoginId = id, Password = pw });
                        Console.WriteLine($"[보냄] REGISTER ({id})");
                        break;

                    case ConsoleKey.I:
                        Console.Write("아이디 : ");
                        id = Console.ReadLine() ?? "";
                        Console.Write("비밀번호 : ");
                        pw = Console.ReadLine() ?? "";
                        break;

                    case ConsoleKey.N:
                        // 먼저 확인(CHECK)만 보내고, 통과하면 받는 쪽에서 확정(CONFIRM)을 보냄
                        Console.Write("닉네임 : ");
                        _pendingNickname = (Console.ReadLine() ?? "").Trim();
                        await PacketHelper.SendAsync(_socket,
                            new NicknamePacket { Type = PacketType.CHECK_NICKNAME, Nickname = _pendingNickname });
                        Console.WriteLine($"[보냄] CHECK_NICKNAME ({_pendingNickname})");
                        break;

                    case ConsoleKey.H:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.HISTORY_REQ });
                        Console.WriteLine("[보냄] HISTORY_REQ");
                        break;

                    case ConsoleKey.T:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.RANKING_REQ });
                        Console.WriteLine("[보냄] RANKING_REQ");
                        break;

                    case ConsoleKey.O:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.ONLINE_REQ });
                        Console.WriteLine("[보냄] ONLINE_REQ");
                        break;

                    case ConsoleKey.M:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.MATCH_REQ });
                        Console.WriteLine("[보냄] MATCH_REQ");
                        break;

                    case ConsoleKey.J:
                        Console.Write("들어갈 친구 닉네임 : ");
                        string target = Console.ReadLine() ?? "";
                        await PacketHelper.SendAsync(_socket, new DropInPacket { TargetNickname = target });
                        Console.WriteLine($"[보냄] DROP_IN -> {target}");
                        break;

                    case ConsoleKey.W: TryMove(0, -1); break;
                    case ConsoleKey.S: TryMove(0, 1); break;
                    case ConsoleKey.A: TryMove(-1, 0); break;
                    case ConsoleKey.D: TryMove(1, 0); break;
                }
            }

            // 5. 종료: 종료 신호 보내고 닫기
            _socket.Shutdown(SocketShutdown.Both);
            _socket.Close();
            _udp.Close();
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

        // 받은 TCP 패킷 종류별로 출력
        private static void HandlePacket(string json)
        {
            PacketBase? head = JsonConvert.DeserializeObject<PacketBase>(json);
            int type = head?.Type ?? 0;

            switch (type)
            {
                case PacketType.REGISTER_RES:
                    ResponsePacket? regRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (regRes != null && regRes.Result)
                    {
                        Console.WriteLine("[가입] 성공 : L을 눌러 로그인하세요");
                    }
                    else
                    {
                        Console.WriteLine($"[가입] 실패 : {regRes?.Code}");
                    }
                    break;

                case PacketType.LOGIN_RES:
                    LoginResPacket? res = JsonConvert.DeserializeObject<LoginResPacket>(json);
                    if (res == null || !res.Result)
                    {
                        Console.WriteLine($"[로그인] 실패 : {res?.Code}");
                        break;
                    }

                    _myId = res.PlayerId;
                    _myNickname = res.Nickname ?? "";

                    if (_myNickname.Length > 0)
                    {
                        Console.WriteLine($"[로그인] 성공 : {_myNickname} (내 번호 {_myId})");
                    }
                    else
                    {
                        Console.WriteLine($"[로그인] 성공 (내 번호 {_myId}) | 닉네임이 없습니다. N을 눌러 정하세요");
                    }
                    break;

                case PacketType.CHECK_NICKNAME_RES:
                    ResponsePacket? checkRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (checkRes == null || !checkRes.Result)
                    {
                        Console.WriteLine($"[닉네임] 사용 불가 : {checkRes?.Code}");
                        break;
                    }

                    // 확인 통과 -> 바로 확정 보내기 (받기 스레드라 기다리지 않고 보냄)
                    Console.WriteLine($"[닉네임] {_pendingNickname} 사용 가능 -> 확정 보냄");
                    _ = PacketHelper.SendAsync(_socket,
                        new NicknamePacket { Type = PacketType.CONFIRM_NICKNAME, Nickname = _pendingNickname });
                    break;

                case PacketType.CONFIRM_NICKNAME_RES:
                    ResponsePacket? confirmRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (confirmRes != null && confirmRes.Result)
                    {
                        _myNickname = _pendingNickname;
                        Console.WriteLine($"[닉네임] {_myNickname}(으)로 정함! M을 눌러 매칭");
                    }
                    else
                    {
                        Console.WriteLine($"[닉네임] 확정 실패 : {confirmRes?.Code}");
                    }
                    break;

                case PacketType.HISTORY_RES:
                    HistoryResPacket? history = JsonConvert.DeserializeObject<HistoryResPacket>(json);
                    if (history == null || !history.Result)
                    {
                        Console.WriteLine($"[전적] 실패 : {history?.Code}");
                        break;
                    }

                    Console.WriteLine($"[전적] {history.PlayCount}판 | 최고 {history.BestScore}점 | " +
                        $"킬 {history.TotalKills} 데스 {history.TotalDeaths} | 아이템 {history.TotalItems}개");
                    Console.WriteLine(HistoryText(history.Games));
                    break;

                case PacketType.RANKING_RES:
                    RankingResPacket? ranking = JsonConvert.DeserializeObject<RankingResPacket>(json);
                    if (ranking == null || !ranking.Result)
                    {
                        Console.WriteLine($"[랭킹] 실패 : {ranking?.Code}");
                        break;
                    }

                    string mine = ranking.MyRank > 0 ? $"{ranking.MyRank}등 ({ranking.MyScore}점)" : "아직 없음 (한 판 하면 들어감)";
                    Console.WriteLine($"[랭킹] 전체 {ranking.Total}명 | 내 순위 {mine} | {ranking.Source}에서 읽음");
                    Console.WriteLine(RankText(ranking.Top));
                    break;

                case PacketType.ONLINE_RES:
                    OnlineResPacket? online = JsonConvert.DeserializeObject<OnlineResPacket>(json);
                    if (online == null || !online.Result)
                    {
                        Console.WriteLine($"[접속 중] 실패 : {online?.Code}");
                        break;
                    }

                    Console.WriteLine($"[접속 중] {online.Source}에서 읽음 | J로 게임 중인 친구 방에 들어갈 수 있음");
                    Console.WriteLine(OnlineText(online.Users));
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

                case PacketType.DROP_IN_RES:
                    ResponsePacket? dropRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (dropRes != null && dropRes.Result)
                    {
                        Console.WriteLine("[난입] 성공 : 친구 방으로 들어갑니다");
                    }
                    else
                    {
                        Console.WriteLine($"[난입] 실패 : {dropRes?.Code}");
                    }
                    break;

                case PacketType.MATCHED:
                    MatchedPacket? matched = JsonConvert.DeserializeObject<MatchedPacket>(json);
                    if (matched == null) break;

                    _myRoomId = matched.RoomId;
                    SaveNames(matched.Members);
                    Console.WriteLine($"[방] {matched.RoomId}번 방 입장 : {MemberText(matched.Members)}");

                    // 방에 들어가면 UDP 주소 등록
                    SendUdp($"{UdpPacket.HELLO}|{_myId}");
                    break;

                case PacketType.ROOM_JOIN:
                    RoomMemberPacket? joined = JsonConvert.DeserializeObject<RoomMemberPacket>(json);
                    if (joined == null) break;

                    _names[joined.PlayerId] = joined.Nickname;
                    Console.WriteLine($"[방] {joined.Nickname} 들어옴 (번호 {joined.PlayerId})");
                    break;

                case PacketType.ROOM_LEAVE:
                    RoomMemberPacket? left = JsonConvert.DeserializeObject<RoomMemberPacket>(json);
                    if (left == null) break;

                    _names.TryRemove(left.PlayerId, out _);
                    Console.WriteLine($"[방] {left.Nickname} 나감 (번호 {left.PlayerId})");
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

                    // UDP는 잃어버릴 수 있어서 한 번 더 등록
                    SendUdp($"{UdpPacket.HELLO}|{_myId}");
                    break;

                case PacketType.ITEM_TAKEN:
                    ItemTakenPacket? taken = JsonConvert.DeserializeObject<ItemTakenPacket>(json);
                    if (taken == null) break;

                    string who = taken.PlayerId == _myId ? "내가" : NameOf(taken.PlayerId);
                    Console.WriteLine($"[아이템] {who} 먹음 -> {taken.Score}점");
                    break;

                case PacketType.KILL:
                    KillPacket? kill = JsonConvert.DeserializeObject<KillPacket>(json);
                    if (kill == null) break;

                    // 내가 먹힘 / 내가 먹음 / 남끼리
                    if (kill.DeadId == _myId)
                    {
                        Console.WriteLine($"[죽음] {NameOf(kill.KillerId)}한테 먹힘! {RESPAWN_SECONDS}초 뒤 부활");
                    }
                    else if (kill.KillerId == _myId)
                    {
                        Console.WriteLine($"[잡아먹기] 내가 {NameOf(kill.DeadId)}를 먹음 (+{kill.Gained}점)");
                    }
                    else
                    {
                        Console.WriteLine($"[잡아먹기] {NameOf(kill.KillerId)} -> {NameOf(kill.DeadId)} (+{kill.Gained}점)");
                    }
                    break;

                case PacketType.RESPAWN:
                    RespawnPacket? respawn = JsonConvert.DeserializeObject<RespawnPacket>(json);
                    if (respawn == null) break;

                    string whoBack = respawn.PlayerId == _myId ? "내가" : NameOf(respawn.PlayerId);
                    Console.WriteLine($"[부활] {whoBack} 다시 나타남 ({respawn.X},{respawn.Y})");
                    break;

                case PacketType.GAME_END:
                    GameEndPacket? end = JsonConvert.DeserializeObject<GameEndPacket>(json);
                    if (end == null) break;

                    _myRoomId = 0;
                    _lastStateBody = "";
                    Console.WriteLine($"[판] 끝 ({end.Reason}) | 1등 {end.Winner} {end.Score}점");
                    Console.WriteLine(BoardText(end.Board));
                    Console.WriteLine("M을 누르면 다시 매칭");
                    break;

                default:
                    Console.WriteLine($"[받음] Type {type} : {json}");
                    break;
            }
        }

        // 이동: 방에 있을 때만, 쿨타임 지났을 때만 MOVE|id|seq|dx|dy
        private static void TryMove(int dx, int dy)
        {
            if (_myRoomId == 0) return;

            // 서버가 약 100ms에 한 칸만 움직이니까 더 빨리 보내도 소용없음
            DateTime now = DateTime.UtcNow;
            if ((now - _lastMoveAt).TotalMilliseconds < MOVE_COOLDOWN_MS) return;
            _lastMoveAt = now;

            _moveSeq++;
            SendUdp($"{UdpPacket.MOVE}|{_myId}|{_moveSeq}|{dx}|{dy}");
        }

        private static void SendUdp(string message)
        {
            byte[] data = Encoding.UTF8.GetBytes(message);
            try
            {
                _udp.SendTo(data, _serverUdp);
            }
            catch (SocketException) { }   // UDP라 실패해도 다음에 또 보냄
        }

        private static async Task UdpReceiveLoopAsync()
        {
            byte[] buffer = new byte[UDP_BUFFER_SIZE];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);

            while (true)
            {
                try
                {
                    SocketReceiveFromResult result = await _udp.ReceiveFromAsync(
                        new ArraySegment<byte>(buffer), SocketFlags.None, any);

                    HandleUdp(Encoding.UTF8.GetString(buffer, 0, result.ReceivedBytes));
                }
                catch (SocketException)
                {
                    // 윈도우: 서버가 꺼져 있으면 예외가 남. 무시하고 계속
                }
                catch (ObjectDisposedException)
                {
                    break;   // Q로 소켓을 닫음
                }
            }
        }

        // 받은 UDP 메시지 종류별로
        private static void HandleUdp(string message)
        {
            string[] parts = message.Split('|');

            switch (parts[0])
            {
                case UdpPacket.STATE:
                    HandleState(parts);
                    break;

                case UdpPacket.ITEMS:
                    HandleItems(parts);
                    break;
            }
        }

        // STATE|AckSeq|id,x,y,점수|... : 위치나 점수가 바뀌었을 때만 출력 (죽은 사람은 안 옴)
        // 출력 예: [위치] fish1*(3,4) 20점 fish2(10,2) 0점 | 가까운 아이템 (5,4) 가로 2 세로 0
        private static void HandleState(string[] parts)
        {
            if (parts.Length < 2) return;

            string body = string.Join("|", parts.Skip(2));
            if (body == _lastStateBody) return;
            _lastStateBody = body;

            string text = "";

            foreach (string one in parts.Skip(2))
            {
                string[] p = one.Split(',');
                if (p.Length < 4) continue;
                if (!int.TryParse(p[0], out int id)) continue;
                if (!int.TryParse(p[1], out int x) || !int.TryParse(p[2], out int y)) continue;

                if (id == _myId)
                {
                    _myX = x;
                    _myY = y;
                }

                string me = id == _myId ? "*" : "";

                if (text.Length > 0) text += " ";
                text += $"{NameOf(id)}{me}({x},{y}) {p[3]}점";
            }

            Console.WriteLine($"[위치] {text}{NearestItemText()}");
        }

        // ITEMS|아이템id,x,y|... : 좌표만 저장 (가까운 아이템 안내용, 출력은 안 함)
        private static void HandleItems(string[] parts)
        {
            _items.Clear();

            foreach (string one in parts.Skip(1))
            {
                string[] p = one.Split(',');
                if (p.Length < 3) continue;
                if (!int.TryParse(p[1], out int x) || !int.TryParse(p[2], out int y)) continue;

                _items.Add((x, y));
            }
        }

        // 내 위치에서 가장 가까운 아이템 (가로 + 는 오른쪽, 세로 + 는 아래)
        private static string NearestItemText()
        {
            if (_items.Count == 0) return "";

            (int X, int Y) best = _items.OrderBy(i => Math.Abs(i.X - _myX) + Math.Abs(i.Y - _myY)).First();

            return $" | 가까운 아이템 ({best.X},{best.Y}) 가로 {best.X - _myX} 세로 {best.Y - _myY}";
        }

        // 번호 -> 닉네임 (모르면 #번호)
        private static string NameOf(int id)
        {
            return _names.TryGetValue(id, out string? name) ? name : $"#{id}";
        }

        // MATCHED의 "1,fish1|2,fish2"로 번호 -> 닉네임 표 새로 만들기
        private static void SaveNames(string members)
        {
            _names.Clear();

            foreach (string one in members.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 2 || !int.TryParse(parts[0], out int id)) continue;

                _names[id] = parts[1];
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

        // "판번호,끝난시각,순위,인원,점수,킬,데스,아이템|..." -> 한 줄에 한 판씩
        // 예: "  #3 12-04 21:48 | 1등/2명 | 50점 | 킬 0 데스 0 | 아이템 5"
        private static string HistoryText(string games)
        {
            if (games.Length == 0) return "  (아직 끝까지 한 판이 없음)";

            string text = "";

            foreach (string one in games.Split('|'))
            {
                string[] p = one.Split(',');
                if (p.Length < 8) continue;

                if (text.Length > 0) text += "\n";
                text += $"  #{p[0]} {p[1]} | {p[2]}등/{p[3]}명 | {p[4]}점 | 킬 {p[5]} 데스 {p[6]} | 아이템 {p[7]}";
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

        // "1,물고기2,50|2,물고기1,50" -> 한 줄에 한 명씩, 나는 "<- 나" 표시
        private static string RankText(string top)
        {
            if (top.Length == 0) return "  (랭킹 비어 있음)";

            string text = "";

            foreach (string one in top.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 3) continue;

                string me = parts[1] == _myNickname ? "  <- 나" : "";

                if (text.Length > 0) text += "\n";
                text += $"  {parts[0]}등 {parts[1]} {parts[2]}점{me}";
            }

            return text;
        }

        // "물고기1,1|물고기2,0" -> 한 줄에 한 명씩 (방번호 0 = 대기실), 나는 "<- 나" 표시
        private static string OnlineText(string users)
        {
            if (users.Length == 0) return "  (아무도 없음)";

            string text = "";

            foreach (string one in users.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 2 || !int.TryParse(parts[1], out int roomId)) continue;

                string where = roomId > 0 ? $"게임 중 ({roomId}번 방)" : "대기실";
                string me = parts[0] == _myNickname ? "  <- 나" : "";

                if (text.Length > 0) text += "\n";
                text += $"  {parts[0]}  {where}{me}";
            }

            return text;
        }
    }
}
