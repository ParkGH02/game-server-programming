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
        private const int STATS_SECONDS = 30;        // [통계] 찍는 간격
        private const int END_WAIT_MS = 3000;        // 종료 때 판들이 끝날 때까지 기다리는 최대 시간
        private const int CLEANUP_SECONDS = 10;      // 오래 가만히 있는 접속 찾는 간격
        private const int LOGIN_TIMEOUT_SECONDS = 60;   // 접속하고 이 시간 안에 로그인 안 하면 끊음
        private const int IDLE_SECONDS = 600;           // 대기실에서 이 시간 동안 아무것도 안 보내면 끊음 (10분)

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

        // 안전한 종료
        private volatile bool _closing = false;
        private readonly TaskCompletionSource _shutdownDone = new();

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

            // 저장 작업자 + 실패한 판 파일 다시 넣기
            Saves.Start();

            // 1. UDP 열기 (받기는 따로 돎)
            Udp.Start();

            // 2. TCP 소켓 열기
            _listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _listenSocket.Bind(new IPEndPoint(ListenAddress, TCP_PORT));
            _listenSocket.Listen(100);
            Console.WriteLine($"[TCP] 포트 {TCP_PORT} 대기 중...");

            // 서버 창 명령 (log, replay, rank, rebuild, who, locks, stats, quit). 입력은 따로 기다림
            _ = ServerConsole.RunAsync();
            Console.WriteLine("[명령] log 닉네임 / replay 판번호 / rank / rebuild / who / locks / stats / quit");

            // 통계는 30초마다, 접속 정리는 10초마다
            _ = RunStatsAsync();
            _ = RunCleanupAsync();

            // 3. 접속 받기 (끝날 때까지 반복). quit이면 소켓이 닫혀서 예외로 빠져나옴
            while (!_closing)
            {
                Socket client;
                try
                {
                    client = await _listenSocket.AcceptAsync();
                }
                catch (Exception ex) when (_closing && (ex is SocketException || ex is ObjectDisposedException))
                {
                    break;
                }

                int id = Interlocked.Increment(ref _nextSessionId);
                var session = new ClientSession(id, client);
                _sessions[id] = session;

                Console.WriteLine($"[접속] 세션 {id} ({client.RemoteEndPoint}) | 현재 {_sessions.Count}명");

                // 4. 세션은 따로 돌게 두고 바로 다음 접속 받기
                _ = session.RunAsync();
            }

            // 종료 정리가 다 끝날 때까지 기다렸다가 돌아감 (돌아가면 프로그램이 끝남)
            await _shutdownDone.Task;
        }

        // 안전한 종료 (서버 창 quit, Ctrl+C)
        // 순서: 새 접속 막기 -> 진행 중인 판 끝내기(결과는 저장 큐로) -> 저장 큐 비우기(실패하면 파일)
        //       -> 접속 끊기(로그인 잠금, 접속표 정리) -> Redis에 남은 명령 보내고 닫기
        // 그냥 창을 닫으면 저장 큐에 남은 판, 진행 중인 판이 사라짐
        public async Task ShutdownAsync()
        {
            if (_closing) return;
            _closing = true;

            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine("[종료] 시작 : 새 접속 막기");
            Console.ResetColor();

            try
            {
                // 1. 새 접속 막기 (AcceptAsync가 예외로 끝남)
                _listenSocket?.Close();

                // 2. 진행 중인 판 끝내기 (각 방 틱이 다음 틱에 끝냄)
                int rooms = Matchmaker.EndAll();
                Console.WriteLine($"[종료] 진행 중인 판 {rooms}개 끝내는 중");

                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (Matchmaker.RoomCount > 0 && wait.ElapsedMilliseconds < END_WAIT_MS)
                {
                    await Task.Delay(GameLoop.TICK_MS);
                }

                // 3. 저장 큐 비우기 (남은 판 저장, 실패하면 파일로)
                Console.WriteLine($"[종료] 저장 대기 {Saves.Pending}개 저장하는 중");
                await Saves.CompleteAsync();

                // 4. 접속 끊기 (로그인 잠금, 접속표는 Disconnect가 정리)
                foreach (ClientSession s in _sessions.Values.ToList())
                {
                    s.Disconnect();
                }

                // 5. Redis에 남은 명령(잠금 풀기 등) 다 보내고 닫기
                await RedisStore.CloseAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("[종료] 끝 : 판 결과 저장, 접속 정리 완료");
                Console.ResetColor();
            }
            finally
            {
                _shutdownDone.TrySetResult();
            }
        }

        // [통계] 30초마다 (끄는 중이면 그만)
        private async Task RunStatsAsync()
        {
            while (!_closing)
            {
                await Task.Delay(STATS_SECONDS * 1000);
                if (!_closing) ServerStats.Print();
            }
        }

        // 오래 가만히 있는 접속 정리 (10초마다)
        // 1. 로그인 안 하고 60초 -> 끊음 (접속만 해 두고 자리 차지하는 것 막기)
        // 2. 로그인했는데 대기실에서 10분 동안 아무것도 안 보냄 -> 끊음 (선 뽑힌 클라처럼 죽은 접속도 여기서 정리)
        //    방에 있거나 매칭 기다리는 사람은 안 끊음 (가만히 있어도 정상)
        private async Task RunCleanupAsync()
        {
            while (!_closing)
            {
                await Task.Delay(CLEANUP_SECONDS * 1000);
                if (_closing) break;

                foreach (ClientSession s in _sessions.Values.ToList())
                {
                    if (s.IsClosed) continue;

                    if (!s.IsLoggedIn && s.ConnectedSeconds >= LOGIN_TIMEOUT_SECONDS)
                    {
                        s.Kick($"로그인 안 하고 {LOGIN_TIMEOUT_SECONDS}초");
                    }
                    else if (s.IsLoggedIn && s.Room == null && !Matchmaker.IsWaiting(s)
                             && s.IdleSeconds >= IDLE_SECONDS)
                    {
                        s.Kick($"대기실에서 {IDLE_SECONDS / 60}분 동안 아무것도 안 함");
                    }
                }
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