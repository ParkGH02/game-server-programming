using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // 서버 본체
    // 하는 일: UDP 7778 열기 -> TCP 7777 열기 -> 접속 받기 -> 세션 만들어서 맡기기 -> 세션 목록 관리
    public class GameServer
    {
        public const int TCP_PORT = 7777;

        public static GameServer Instance { get; private set; } = null!;

        public Matchmaker Matchmaker { get; } = new();
        public UdpServer Udp { get; } = new();

        private Socket _listenSocket = null!;
        private readonly ConcurrentDictionary<int, ClientSession> _sessions = new();
        private int _nextSessionId = 0;

        public int SessionCount => _sessions.Count;

        public GameServer()
        {
            Instance = this;
        }

        public async Task StartAsync()
        {
            // 0. DB 연결 확인 (실패해도 서버는 켜짐)
            await Db.CheckAsync();

            // 1. UDP 열기 (받기는 따로 돎)
            Udp.Start();

            // 2. TCP 소켓 열기
            _listenSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _listenSocket.Bind(new IPEndPoint(IPAddress.Any, TCP_PORT));
            _listenSocket.Listen(100);
            Console.WriteLine($"[TCP] 포트 {TCP_PORT} 대기 중...");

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
            return _sessions.Values.FirstOrDefault(s => s.IsLoggedIn && s.Nickname == nickname);
        }
    }
}