using System;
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
    // 콘솔 테스트 클라이언트 (네트워크 쪽)
    // 흐름: 접속 -> 아이디/비번 입력 -> 키 눌러서 패킷 보내기 + 받은 패킷을 로그, 맵 데이터로
    // 화면 그리기(맵, 이름표, 로그, 입력 줄)는 Screen.cs. partial = 클래스 하나를 파일 두 개에 나눠 씀
    // TCP: 가입, 로그인, 닉네임, 전적, 랭킹, 접속 중 목록, 매칭, 난입, 판 시작/끝, 아이템 먹음, 잡아먹기, 부활 / UDP: 이동(MOVE) 보내기, 위치(STATE), 아이템(ITEMS) 받기
    internal partial class Program
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int SERVER_PORT = 7777;
        private const int SERVER_UDP_PORT = 7778;
        private const int MOVE_COOLDOWN_MS = 100;   // 서버 걸음 간격(3틱, 약 100ms)과 맞춤
        private const int FAKE_LAG_MS = 200;        // G로 켜는 가짜 지연 (테스트용)
        private const int MAX_PENDING = 5;          // 서버도 사람마다 입력을 5개까지만 쌓음 (넘으면 옛것을 버림)
        private const int UDP_BUFFER_SIZE = 4096;

        // 서버 규칙과 맞춤 (표시용)
        private const int RESPAWN_SECONDS = 5;   // GameLoop
        private const int SAFE_SECONDS = 3;      // GameLoop
        private const int RADIUS_STEP = 50;      // Player
        private const int MAX_RADIUS = 5;        // Player
        private const int MAP_WIDTH = 40;        // GameLoop
        private const int MAP_HEIGHT = 20;       // GameLoop

        private const string MARKS = "123456789ABCDEFGHJ";   // 남한테 붙일 맵 글자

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
        private static DateTime _moveFrom = DateTime.MinValue;   // 판 시작 시각. 그 전 입력은 서버가 안 씀 -> 안 보냄

        // 클라 예측 : 키를 누르면 내 화면에서 먼저 한 칸 움직이고, STATE가 오면 서버 위치로 다시 맞춤(보정)
        // 위치를 정하는 건 여전히 서버 (서버 권위). 클라는 서버 규칙(한 칸, 맵 밖 막기)대로 미리 그려 보기만 함
        // _pending : 보냈는데 서버가 아직 처리했다고(AckSeq) 안 알려 준 입력. _lock 안에서만
        private static readonly List<(int Seq, int Dx, int Dy)> _pending = new();
        private static volatile bool _predict = true;    // P로 켜고 끔 (차이 비교용)
        private static volatile bool _fakeLag = false;   // G로 켜고 끔. 같은 PC는 지연이 거의 없어서 예측 효과를 보려고 MOVE를 늦게 보냄

        // 화면에 그릴 데이터. 받기 스레드(TCP, UDP)와 그리기 작업이 같이 써서 _lock 안에서만 읽고 씀
        private static readonly object _lock = new();
        private static readonly Dictionary<int, string> _names = new();                       // 번호 -> 닉네임 (방 사람)
        private static readonly Dictionary<int, char> _marks = new();                         // 번호 -> 맵 글자 (나 빼고)
        private static readonly Dictionary<int, (int X, int Y, int Score)> _players = new();  // STATE (살아 있는 사람만)
        private static readonly Dictionary<int, DateTime> _safeUntil = new();                 // 부활 무적 끝나는 시각
        private static readonly List<(int X, int Y)> _items = new();
        private static string _lastStateBody = "";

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

            // UDP 소켓 (포트는 아무거나 받음)
            _serverUdp = new IPEndPoint(IPAddress.Parse(SERVER_IP), SERVER_UDP_PORT);
            _udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _udp.Bind(new IPEndPoint(IPAddress.Any, 0));

            // 2. 그리기, 받기는 따로 돌림
            Console.CursorVisible = false;
            _ = RenderLoopAsync();
            _ = ReceiveLoopAsync();
            _ = UdpReceiveLoopAsync();
            Log(Tag("[클라]", GOOD), P(" 서버 연결됨"));

            // 3. 아이디, 비번 입력 (비번은 * 로 가림. 보내는 건 L 로그인 / R 가입)
            string id = ReadInput("아이디 : ");
            string pw = ReadPassword("비밀번호 : ");

            // 4. 키 입력
            while (true)
            {
                ConsoleKey key = Console.ReadKey(true).Key;

                if (key == ConsoleKey.Q) break;

                switch (key)
                {
                    case ConsoleKey.L:
                        await PacketHelper.SendAsync(_socket, new LoginPacket { LoginId = id, Password = pw });
                        LogSent($"LOGIN ({id})");
                        break;

                    case ConsoleKey.R:
                        await PacketHelper.SendAsync(_socket, new RegisterPacket { LoginId = id, Password = pw });
                        LogSent($"REGISTER ({id})");
                        break;

                    case ConsoleKey.I:
                        id = ReadInput("아이디 : ");
                        pw = ReadPassword("비밀번호 : ");
                        break;

                    case ConsoleKey.N:
                        // 먼저 확인(CHECK)만 보내고, 통과하면 받는 쪽에서 확정(CONFIRM)을 보냄
                        _pendingNickname = ReadInput("닉네임 : ").Trim();
                        await PacketHelper.SendAsync(_socket,
                            new NicknamePacket { Type = PacketType.CHECK_NICKNAME, Nickname = _pendingNickname });
                        LogSent($"CHECK_NICKNAME ({_pendingNickname})");
                        break;

                    case ConsoleKey.H:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.HISTORY_REQ });
                        LogSent("HISTORY_REQ");
                        break;

                    case ConsoleKey.T:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.RANKING_REQ });
                        LogSent("RANKING_REQ");
                        break;

                    case ConsoleKey.O:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.ONLINE_REQ });
                        LogSent("ONLINE_REQ");
                        break;

                    case ConsoleKey.M:
                        await PacketHelper.SendAsync(_socket, new PacketBase { Type = PacketType.MATCH_REQ });
                        LogSent("MATCH_REQ");
                        break;

                    case ConsoleKey.J:
                        string target = ReadInput("들어갈 친구 닉네임 : ");
                        await PacketHelper.SendAsync(_socket, new DropInPacket { TargetNickname = target });
                        LogSent($"DROP_IN -> {target}");
                        break;

                    case ConsoleKey.P:
                        _predict = !_predict;
                        Log(Tag("[예측]", INFO), P(_predict ? " 켬 : 키를 누르면 바로 움직임" : " 끔 : 서버 STATE가 와야 움직임"));
                        break;

                    case ConsoleKey.G:
                        _fakeLag = !_fakeLag;
                        Log(Tag("[지연]", INFO), P(_fakeLag ? $" 켬 : 이동을 {FAKE_LAG_MS}ms 늦게 보냄 (테스트용)" : " 끔"));
                        break;

                    case ConsoleKey.W: TryMove(0, -1); break;
                    case ConsoleKey.S: TryMove(0, 1); break;
                    case ConsoleKey.A: TryMove(-1, 0); break;
                    case ConsoleKey.D: TryMove(1, 0); break;
                }
            }

            // 5. 종료: 그리기 멈추고 -> 종료 신호 보내고 닫기
            _quit = true;
            lock (_screen)
            {
                Console.ResetColor();
                Console.Clear();
                Console.CursorVisible = true;
            }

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
                if (!_quit) Log(Tag("[클라]", BAD), P($" 수신 오류 : {ex.Message}"));
            }

            if (!_quit) Log(Tag("[클라]", BAD), P(" 서버와 연결이 끊겼습니다."));
        }

        // 받은 TCP 패킷 종류별로 로그 (화면은 그리기 작업이 그림)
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
                        Log(Tag("[가입]", GOOD), P(" 성공 : L을 눌러 로그인하세요"));
                    }
                    else
                    {
                        Log(Tag("[가입]", BAD), P($" 실패 : {regRes?.Code}"));
                    }
                    break;

                case PacketType.LOGIN_RES:
                    LoginResPacket? res = JsonConvert.DeserializeObject<LoginResPacket>(json);
                    if (res == null || !res.Result)
                    {
                        Log(Tag("[로그인]", BAD), P($" 실패 : {res?.Code}"));
                        break;
                    }

                    _myId = res.PlayerId;
                    _myNickname = res.Nickname ?? "";

                    if (_myNickname.Length > 0)
                    {
                        Log(Tag("[로그인]", GOOD), P(" 성공 : "), new Part(_myNickname, ME), P($" (내 번호 {_myId})"));
                    }
                    else
                    {
                        Log(Tag("[로그인]", GOOD), P($" 성공 (내 번호 {_myId}) | 닉네임이 없습니다. N을 눌러 정하세요"));
                    }
                    break;

                case PacketType.CHECK_NICKNAME_RES:
                    ResponsePacket? checkRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (checkRes == null || !checkRes.Result)
                    {
                        Log(Tag("[닉네임]", BAD), P($" 사용 불가 : {checkRes?.Code}"));
                        break;
                    }

                    // 확인 통과 -> 바로 확정 보내기 (받기 스레드라 기다리지 않고 보냄)
                    Log(Tag("[닉네임]", INFO), P($" {_pendingNickname} 사용 가능 -> 확정 보냄"));
                    _ = PacketHelper.SendAsync(_socket,
                        new NicknamePacket { Type = PacketType.CONFIRM_NICKNAME, Nickname = _pendingNickname });
                    break;

                case PacketType.CONFIRM_NICKNAME_RES:
                    ResponsePacket? confirmRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (confirmRes != null && confirmRes.Result)
                    {
                        _myNickname = _pendingNickname;
                        Log(Tag("[닉네임]", GOOD), P(" "), new Part(_myNickname, ME), P("(으)로 정함! M을 눌러 매칭"));
                    }
                    else
                    {
                        Log(Tag("[닉네임]", BAD), P($" 확정 실패 : {confirmRes?.Code}"));
                    }
                    break;

                case PacketType.HISTORY_RES:
                    HistoryResPacket? history = JsonConvert.DeserializeObject<HistoryResPacket>(json);
                    if (history == null || !history.Result)
                    {
                        Log(Tag("[전적]", BAD), P($" 실패 : {history?.Code}"));
                        break;
                    }

                    Log(Tag("[전적]", HEAD), P($" {history.PlayCount}판 | 최고 {history.BestScore}점 | " +
                        $"킬 {history.TotalKills} 데스 {history.TotalDeaths} | 아이템 {history.TotalItems}개"));
                    LogHistory(history.Games);
                    break;

                case PacketType.RANKING_RES:
                    RankingResPacket? ranking = JsonConvert.DeserializeObject<RankingResPacket>(json);
                    if (ranking == null || !ranking.Result)
                    {
                        Log(Tag("[랭킹]", BAD), P($" 실패 : {ranking?.Code}"));
                        break;
                    }

                    string mine = ranking.MyRank > 0 ? $"{ranking.MyRank}등 ({ranking.MyScore}점)" : "아직 없음 (한 판 하면 들어감)";
                    Log(Tag("[랭킹]", HEAD), P($" 전체 {ranking.Total}명 | 내 순위 {mine} | {ranking.Source}에서 읽음"));
                    LogRanking(ranking.Top);
                    break;

                case PacketType.ONLINE_RES:
                    OnlineResPacket? online = JsonConvert.DeserializeObject<OnlineResPacket>(json);
                    if (online == null || !online.Result)
                    {
                        Log(Tag("[접속 중]", BAD), P($" 실패 : {online?.Code}"));
                        break;
                    }

                    Log(Tag("[접속 중]", HEAD), P($" {online.Source}에서 읽음 | J로 게임 중인 친구 방에 들어갈 수 있음"));
                    LogOnline(online.Users);
                    break;

                case PacketType.MATCH_RES:
                    ResponsePacket? matchRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (matchRes != null && matchRes.Result)
                    {
                        Log(Tag("[매칭]", INFO), P(" 요청 접수 : 사람 기다리는 중..."));
                    }
                    else
                    {
                        Log(Tag("[매칭]", BAD), P($" 실패 : {matchRes?.Code}"));
                    }
                    break;

                case PacketType.DROP_IN_RES:
                    ResponsePacket? dropRes = JsonConvert.DeserializeObject<ResponsePacket>(json);
                    if (dropRes != null && dropRes.Result)
                    {
                        Log(Tag("[난입]", GOOD), P(" 성공 : 친구 방으로 들어갑니다"));
                    }
                    else
                    {
                        Log(Tag("[난입]", BAD), P($" 실패 : {dropRes?.Code}"));
                    }
                    break;

                case PacketType.MATCHED:
                    MatchedPacket? matched = JsonConvert.DeserializeObject<MatchedPacket>(json);
                    if (matched == null) break;

                    _myRoomId = matched.RoomId;
                    SaveNames(matched.Members);
                    Log(MemberLine(matched.RoomId));

                    // 방에 들어가면 UDP 주소 등록
                    SendUdp($"{UdpPacket.HELLO}|{_myId}");
                    break;

                case PacketType.ROOM_JOIN:
                    RoomMemberPacket? joined = JsonConvert.DeserializeObject<RoomMemberPacket>(json);
                    if (joined == null) break;

                    lock (_lock)
                    {
                        _names[joined.PlayerId] = joined.Nickname;
                        if (joined.PlayerId != _myId) _marks[joined.PlayerId] = NextMark();
                    }
                    Log(Tag("[방]", INFO), P(" "), Who(joined.PlayerId), P(" 들어옴"));
                    break;

                case PacketType.ROOM_LEAVE:
                    RoomMemberPacket? left = JsonConvert.DeserializeObject<RoomMemberPacket>(json);
                    if (left == null) break;

                    Log(Tag("[방]", INFO), P(" "), Who(left.PlayerId), P(" 나감"));
                    lock (_lock)
                    {
                        _names.Remove(left.PlayerId);
                        _marks.Remove(left.PlayerId);
                        _players.Remove(left.PlayerId);
                    }
                    break;

                case PacketType.GAME_START:
                    GameStartPacket? start = JsonConvert.DeserializeObject<GameStartPacket>(json);
                    if (start == null) break;

                    if (start.Wait > 0)
                    {
                        Log(Tag("[판]", HEAD), P($" {start.Wait}초 뒤 시작 | 제한 {start.Remain}초"));
                    }
                    else
                    {
                        Log(Tag("[판]", HEAD), P($" 진행 중에 들어옴 | 남은 시간 {start.Remain}초"));
                    }

                    _moveFrom = DateTime.UtcNow.AddSeconds(start.Wait);

                    // UDP는 잃어버릴 수 있어서 한 번 더 등록
                    SendUdp($"{UdpPacket.HELLO}|{_myId}");
                    break;

                case PacketType.ITEM_TAKEN:
                    ItemTakenPacket? taken = JsonConvert.DeserializeObject<ItemTakenPacket>(json);
                    if (taken == null) break;

                    Log(Tag("[아이템]", ITEM), P(" "), Who(taken.PlayerId), P($" 먹음 -> {taken.Score}점"));
                    break;

                case PacketType.KILL:
                    KillPacket? kill = JsonConvert.DeserializeObject<KillPacket>(json);
                    if (kill == null) break;

                    // 내가 먹힘 / 그 밖 (내가 먹음, 남끼리)
                    if (kill.DeadId == _myId)
                    {
                        Log(Tag("[죽음]", BAD), P(" "), Who(kill.KillerId), P($"한테 먹힘! {RESPAWN_SECONDS}초 뒤 부활"));
                    }
                    else
                    {
                        Log(Tag("[잡아먹기]", GOOD), P(" "), Who(kill.KillerId), P(" -> "), Who(kill.DeadId), P($" (+{kill.Gained}점)"));
                    }
                    break;

                case PacketType.RESPAWN:
                    RespawnPacket? respawn = JsonConvert.DeserializeObject<RespawnPacket>(json);
                    if (respawn == null) break;

                    lock (_lock)
                    {
                        _safeUntil[respawn.PlayerId] = DateTime.UtcNow.AddSeconds(SAFE_SECONDS);
                    }
                    Log(Tag("[부활]", INFO), P(" "), Who(respawn.PlayerId), P($" 다시 나타남 ({respawn.X},{respawn.Y}) | 무적 {SAFE_SECONDS}초"));
                    break;

                case PacketType.GAME_END:
                    GameEndPacket? end = JsonConvert.DeserializeObject<GameEndPacket>(json);
                    if (end == null) break;

                    Log(Tag("[판]", HEAD), P($" 끝 ({end.Reason}) | 1등 "), Nick(end.Winner), P($" {end.Score}점"));
                    LogBoard(end.Board);
                    Log(P("M을 누르면 다시 매칭"));

                    // 맵 비우기
                    _myRoomId = 0;
                    lock (_lock)
                    {
                        _players.Clear();
                        _pending.Clear();
                        _items.Clear();
                        _safeUntil.Clear();
                        _lastStateBody = "";
                    }
                    break;

                default:
                    Log(new Part($"[받음] Type {type} : {json}", DIM));
                    break;
            }
        }

        // 이동: 방에 있을 때만, 쿨타임 지났을 때만 MOVE|id|seq|dx|dy
        private static void TryMove(int dx, int dy)
        {
            if (_myRoomId == 0) return;

            // 서버가 약 100ms에 한 칸만 움직이니까 더 빨리 보내도 소용없음
            DateTime now = DateTime.UtcNow;
            if (now < _moveFrom) return;   // 판 시작 전 (예측과 서버가 어긋나지 않게)
            if ((now - _lastMoveAt).TotalMilliseconds < MOVE_COOLDOWN_MS) return;
            _lastMoveAt = now;

            _moveSeq++;

            // 예측 : 살아 있으면(STATE에 내가 있으면) 입력을 남겨 두고 내 화면에서 먼저 한 칸
            // 보내기 전에 남겨야 함 (보내자마자 STATE가 오면 이 입력이 처리된 걸 못 알아챔)
            lock (_lock)
            {
                if (_players.TryGetValue(_myId, out (int X, int Y, int Score) me))
                {
                    _pending.Add((_moveSeq, dx, dy));
                    if (_pending.Count > MAX_PENDING) _pending.RemoveAt(0);   // 서버가 계속 처리를 안 하면 화면만 멀리 가지 않게
                    if (_predict) _players[_myId] = (StepX(me.X, dx), StepY(me.Y, dy), me.Score);
                }
            }
            _dirty = true;

            string move = $"{UdpPacket.MOVE}|{_myId}|{_moveSeq}|{dx}|{dy}";
            if (_fakeLag) _ = SendUdpLaterAsync(move, FAKE_LAG_MS);
            else SendUdp(move);
        }

        // 서버 MovePlayers와 같은 규칙 : 한 칸, 맵 밖으로 못 나감
        private static int StepX(int x, int dx) => Math.Clamp(x + dx, 0, MAP_WIDTH - 1);
        private static int StepY(int y, int dy) => Math.Clamp(y + dy, 0, MAP_HEIGHT - 1);

        private static async Task SendUdpLaterAsync(string message, int delayMs)
        {
            await Task.Delay(delayMs);
            SendUdp(message);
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

        // STATE|AckSeq|id,x,y,점수|... : 위치, 점수만 저장 (그리기는 맵이). 죽은 사람은 안 옴
        // AckSeq = 서버가 마지막으로 처리한 내 MOVE 번호 -> 보정에 씀
        private static void HandleState(string[] parts)
        {
            if (parts.Length < 2 || !int.TryParse(parts[1], out int ack)) return;

            string body = string.Join("|", parts.Skip(2));
            string fix = "";

            lock (_lock)
            {
                // 위치도 처리 번호도 같으면 다시 안 그림
                string key = ack + "|" + body;
                if (key == _lastStateBody) return;
                _lastStateBody = key;

                // 지금 화면에 그리고 있던 내 위치 (예측이 맞았는지 비교용)
                bool hadMe = _players.TryGetValue(_myId, out (int X, int Y, int Score) shown);

                _players.Clear();
                foreach (string one in parts.Skip(2))
                {
                    string[] p = one.Split(',');
                    if (p.Length < 4) continue;
                    if (!int.TryParse(p[0], out int id)) continue;
                    if (!int.TryParse(p[1], out int x) || !int.TryParse(p[2], out int y)) continue;
                    if (!int.TryParse(p[3], out int score)) continue;

                    _players[id] = (x, y, score);
                }

                (int X, int Y)? now = Reconcile(ack);
                if (hadMe && now != null && (now.Value.X != shown.X || now.Value.Y != shown.Y))
                {
                    fix = $" 서버와 달라서 맞춤 ({shown.X},{shown.Y}) -> ({now.Value.X},{now.Value.Y})";
                }
            }

            if (_predict && fix != "") Log(Tag("[예측]", DIM), P(fix));
            _dirty = true;
        }

        // 보정 : 서버가 처리한 입력(AckSeq 이하)은 버리고, 남은 입력을 서버 위치에 다시 적용 (_lock 안에서 부름)
        // 죽어서 STATE에 내가 없으면 남은 입력도 버림 (서버도 죽은 동안 입력을 버림)
        // 반환 : 그릴 내 위치 (죽었으면 null)
        private static (int X, int Y)? Reconcile(int ack)
        {
            _pending.RemoveAll(m => m.Seq <= ack);

            if (!_players.TryGetValue(_myId, out (int X, int Y, int Score) server))
            {
                _pending.Clear();
                return null;
            }

            if (!_predict) return (server.X, server.Y);

            int x = server.X;
            int y = server.Y;
            foreach (var (_, dx, dy) in _pending)
            {
                x = StepX(x, dx);
                y = StepY(y, dy);
            }

            _players[_myId] = (x, y, server.Score);
            return (x, y);
        }

        // ITEMS|아이템id,x,y|... : 좌표만 저장
        private static void HandleItems(string[] parts)
        {
            lock (_lock)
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

            _dirty = true;
        }

        // ---- 방 사람 표 ----

        // MATCHED의 "1,fish1|2,fish2"로 번호 -> 닉네임, 맵 글자 표 새로 만들기 (나는 글자 없이 @)
        private static void SaveNames(string members)
        {
            lock (_lock)
            {
                _names.Clear();
                _marks.Clear();
                _players.Clear();
                _pending.Clear();
                _items.Clear();
                _safeUntil.Clear();
                _lastStateBody = "";

                foreach (string one in members.Split('|'))
                {
                    string[] parts = one.Split(',');
                    if (parts.Length < 2 || !int.TryParse(parts[0], out int id)) continue;

                    _names[id] = parts[1];
                    if (id != _myId) _marks[id] = NextMark();
                }
            }
        }

        // 아직 안 쓴 맵 글자 (lock 안에서만 부름)
        private static char NextMark()
        {
            foreach (char c in MARKS)
            {
                if (!_marks.ContainsValue(c)) return c;
            }

            return '?';
        }
    }
}