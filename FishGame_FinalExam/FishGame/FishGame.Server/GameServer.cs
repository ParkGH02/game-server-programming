using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // 서버 본체
    // 하는 일: DB 확인 -> UDP 7778 열기 -> TCP 7777 열기 -> 접속 받기 -> 세션 만들어서 맡기기 -> 세션 목록 관리
    public class GameServer
    {
        public const int TCP_PORT = 7777;

        // 접속 받는 주소 (TCP, UDP 같이). 기본은 이 PC만, 실행 인자 --public 이면 IPAddress.Any
        public static IPAddress ListenAddress { get; set; } = IPAddress.Loopback;

        public static GameServer Instance { get; private set; } = null!;

        public Matchmaker Matchmaker { get; } = new();
        public UdpServer Udp { get; } = new();
        public SaveQueue Saves { get; } = new();

        private Socket _listenSocket = null!;
        private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();
        private int _nextSessionId = 0;

        // 로그인 중인 계정 (DB 번호 -> 세션 번호). 같은 계정 중복 로그인 막기
        private readonly ConcurrentDictionary<int, int> _online = new();

        public int SessionCount => _sessions.Count;

        public GameServer()
        {
            Instance = this;
        }

        public async Task StartAsync()
        {
            // 0. DB 연결 확인 (MySQL, MongoDB, Redis. 실패해도 서버는 켜짐) + 저장 작업자 띄우기
            await Db.CheckAsync();
            await MongoStore.ConnectAsync();
            await RedisStore.ConnectAsync();

            // 랭킹: 시작 때 MySQL 원본으로 채우고, Redis가 다시 붙을 때마다 또 채움
            await RankingCache.SyncAsync("서버 시작");
            RedisStore.Reconnected += () => _ = RankingCache.SyncAsync("Redis 다시 연결");

            // 접속표: 시작 때 지난번에 남은 것 지우기, Redis가 다시 붙으면 메모리로 다시 채움
            await PresenceCache.SyncAsync("서버 시작");
            RedisStore.Reconnected += () => _ = PresenceCache.SyncAsync("Redis 다시 연결");

            // 로그인 잠금: 20초마다 연장, Redis가 다시 붙으면 바로 다시 잡기
            _ = LoginLock.RunRefreshAsync();
            RedisStore.Reconnected += () => _ = LoginLock.SyncAsync("Redis 다시 연결");
            Console.WriteLine($"[로그인] 중복 로그인 잠금 : Redis fish:login:{{DB 번호}} (이 서버 번호 {LoginLock.ServerId})");

            _ = Saves.RunAsync();

            // 1. UDP 열기 (받기는 따로 돎)
            Udp.Start();

            // 2. TCP 소켓 열기
            _listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _listenSocket.Bind(new IPEndPoint(ListenAddress, TCP_PORT));
            _listenSocket.Listen(100);
            Console.WriteLine($"[TCP] 포트 {TCP_PORT} 대기 중...");

            // 서버 창 명령 (log, replay, rank, rebuild, who, locks). 입력은 따로 기다림
            _ = ServerConsole.RunAsync();
            Console.WriteLine("[명령] log 닉네임 / replay 판번호 / rank / rebuild / who / locks");

            // 3. 접속 받기 (끝날 때까지 반복)
            while (true)
            {
                Socket client = await _listenSocket.AcceptAsync();

                int id = Interlocked.Increment(ref _nextSessionId);
                var session = new ClientSession(id, client);
                _sessions[id] = session;

                Console.WriteLine($"[접속] 세션 {id} ({client.RemoteEndPoint}) | 현재 {_sessions.Count}명");

                // 4. 세션은 따로 돌게 두고 바로 다음 접속 받기
                _ = session.RunAsync();
            }
        }

        public void RemoveSession(int id)
        {
            _sessions.TryRemove(id, out _);
        }

        public ClientSession? FindSession(int id)
        {
            return _sessions.TryGetValue(id, out ClientSession? s) ? s : null;
        }

        // 로그인한 사람 중 닉네임으로 찾기 (없으면 null). 난입에서 씀
        public ClientSession? FindByNickname(string nickname)
        {
            return _sessions.Values.FirstOrDefault(s => s.IsLoggedIn && s.HasNickname && s.Nickname == nickname);
        }

        // 접속 중 목록 (로그인 + 닉네임 있는 사람, 닉네임 순). 방에 있으면 방 번호, 없으면 0
        // 접속표의 원본. Redis가 죽었을 때 대신 쓰고, Redis를 다시 채울 때도 씀
        public List<PresenceCache.Entry> OnlineList()
        {
            return _sessions.Values
                .Where(s => s.IsLoggedIn && s.HasNickname && !s.IsClosed)
                .OrderBy(s => s.Nickname, StringComparer.Ordinal)
                .Select(s => new PresenceCache.Entry { Nickname = s.Nickname, RoomId = s.Room?.Id ?? 0 })
                .ToList();
        }

        // 로그인한 세션 전부 (닉네임 없어도). 로그인 잠금 연장에서 씀
        public List<ClientSession> LoggedInSessions()
        {
            return _sessions.Values.Where(s => s.IsLoggedIn && !s.IsClosed).ToList();
        }

        // 로그인 중 표에 넣기. 이미 있으면(다른 창에서 로그인 중) false
        public bool TryAddOnline(int dbId, int sessionId)
        {
            return _online.TryAdd(dbId, sessionId);
        }

        // 로그인 중 표에서 빼기 (그 세션이 넣은 것만)
        public void RemoveOnline(int dbId, int sessionId)
        {
            _online.TryRemove(new KeyValuePair<int, int>(dbId, sessionId));
        }
    }
}