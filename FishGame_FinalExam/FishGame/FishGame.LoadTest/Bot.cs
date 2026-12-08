using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using FishGame.Server;
using Newtonsoft.Json;

namespace FishGame.LoadTest
{
    // 봇 하나의 결과 (끝나고 Program이 모아서 표로)
    public class BotResult
    {
        public bool LoggedIn { get; set; }
        public double LoginMs { get; set; }
        public List<double> RankMs { get; } = new();
        public List<string> RankSources { get; } = new();   // "Redis" / "MySQL"
        public bool Matched { get; set; }
        public bool GotGameEnd { get; set; }
        public int StateCount { get; set; }        // 방에 있는 동안 받은 STATE 수
        public double RoomSeconds { get; set; }    // 방에 있던 시간 (MATCHED -> GAME_END)
        public string? Error { get; set; }         // 실패했으면 어디서 왜
    }

    // 봇 하나 = 사람 한 명처럼 행동
    // 흐름: 접속 -> 가입(이미 있으면 넘어감) -> 로그인 -> 닉네임(없으면) -> 랭킹 RANK_TIMES번 -> 매칭 -> 판 동안 이동 -> 판 끝 -> 끊기
    // 받기는 TCP, UDP 따로 돌리고, 응답은 종류(Type)별로 기다림 (_waits)
    public class Bot
    {
        private const string SERVER_IP = "127.0.0.1";
        private const int SERVER_PORT = 7777;
        private const int SERVER_UDP_PORT = 7778;
        private const string PASSWORD = "bot1234";
        private const int DB_GAP_MS = 600;            // 서버는 DB 요청을 0.5초에 1번까지 받음 -> 조금 넉넉하게
        private const int RANK_TIMES = 3;             // 매칭 전에 랭킹 몇 번 재나
        private const int MOVE_MS = 100;              // 서버 걸음 간격(3틱, 약 100ms)과 맞춤
        private const int RESPONSE_TIMEOUT_MS = 15000;
        private const int MATCH_TIMEOUT_SECONDS = 30;  // 이 안에 방이 안 잡히면 포기
        private const int GAME_TIMEOUT_SECONDS = 600;  // 판이 이 안에 안 끝나면 포기
        private const int UDP_BUFFER_SIZE = 4096;

        public string LoginId { get; }
        public string Nickname { get; }
        public BotResult Result { get; } = new();

        private readonly Socket _tcp = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        private readonly Socket _udp = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        private readonly IPEndPoint _serverUdp = new(IPAddress.Parse(SERVER_IP), SERVER_UDP_PORT);

        // 응답 종류 -> 기다리는 곳. 받은 JSON과 받은 시각(Stopwatch)을 넘김
        private readonly ConcurrentDictionary<int, TaskCompletionSource<(string Json, long At)>> _waits = new();

        // 방, 판 상태 (받기 작업과 봇 흐름이 같이 봄 -> volatile)
        private volatile int _myId;
        private volatile bool _inRoom;
        private volatile bool _closed;
        private int _stateCount;   // UDP 받기 작업이 더하고 봇 흐름이 읽음 -> Interlocked
        private int _moveSeq;
        private long _lastDbAt;
        private readonly TaskCompletionSource _matched = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _gameEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Bot(int number)
        {
            LoginId = $"bot_{number:000}";   // 지울 때 bot_ 으로 찾음
            Nickname = $"봇{number:000}";
        }

        public async Task RunAsync()
        {
            try
            {
                await RunStepsAsync();
            }
            catch (Exception ex)
            {
                Result.Error ??= ex.Message;
            }
            finally
            {
                Close();
            }
        }

        private async Task RunStepsAsync()
        {
            // 1. 접속
            await _tcp.ConnectAsync(SERVER_IP, SERVER_PORT);
            _udp.Bind(new IPEndPoint(IPAddress.Any, 0));
            _ = ReceiveTcpAsync();
            _ = ReceiveUdpAsync();

            // 2. 가입 (이미 있으면 IdAlreadyExists -> 그냥 로그인)
            ResponsePacket? reg = await RequestAsync<ResponsePacket>(
                new RegisterPacket { LoginId = LoginId, Password = PASSWORD }, PacketType.REGISTER_RES, null);
            if (reg == null) { Result.Error = "가입 응답 없음"; return; }
            if (!reg.Result && reg.Code != ResultCode.IdAlreadyExists) { Result.Error = $"가입 실패 {reg.Code}"; return; }

            // 3. 로그인 (시간 잼)
            var loginMs = new List<double>();
            LoginResPacket? login = await RequestAsync<LoginResPacket>(
                new LoginPacket { LoginId = LoginId, Password = PASSWORD }, PacketType.LOGIN_RES, loginMs);
            if (login == null) { Result.Error = "로그인 응답 없음"; return; }
            if (!login.Result) { Result.Error = $"로그인 실패 {login.Code}"; return; }

            Result.LoggedIn = true;
            Result.LoginMs = loginMs[0];
            _myId = login.PlayerId;
            Program.AddLoggedIn();

            // 4. 닉네임 (처음 돌릴 때만. 확인 -> 확정)
            if (string.IsNullOrEmpty(login.Nickname))
            {
                ResponsePacket? check = await RequestAsync<ResponsePacket>(
                    new NicknamePacket { Type = PacketType.CHECK_NICKNAME, Nickname = Nickname }, PacketType.CHECK_NICKNAME_RES, null);
                if (check == null || !check.Result) { Result.Error = $"닉네임 확인 실패 {check?.Code}"; return; }

                ResponsePacket? confirm = await RequestAsync<ResponsePacket>(
                    new NicknamePacket { Type = PacketType.CONFIRM_NICKNAME, Nickname = Nickname }, PacketType.CONFIRM_NICKNAME_RES, null);
                if (confirm == null || !confirm.Result) { Result.Error = $"닉네임 확정 실패 {confirm?.Code}"; return; }
            }

            // 5. 랭킹 (시간 잼, 어디서 읽었나)
            for (int i = 0; i < RANK_TIMES; i++)
            {
                RankingResPacket? rank = await RequestAsync<RankingResPacket>(
                    new PacketBase { Type = PacketType.RANKING_REQ }, PacketType.RANKING_RES, Result.RankMs);
                if (rank == null || !rank.Result) { Result.Error = $"랭킹 실패 {rank?.Code}"; return; }
                Result.RankSources.Add(rank.Source);
            }

            // 6. 매칭 (MATCHED가 오면 _matched)
            ResponsePacket? match = await RequestAsync<ResponsePacket>(
                new PacketBase { Type = PacketType.MATCH_REQ }, PacketType.MATCH_RES, null);
            if (match == null || !match.Result) { Result.Error = $"매칭 실패 {match?.Code}"; return; }

            if (await Task.WhenAny(_matched.Task, Task.Delay(MATCH_TIMEOUT_SECONDS * 1000)) != _matched.Task)
            {
                Result.Error = $"{MATCH_TIMEOUT_SECONDS}초 동안 방이 안 잡힘 (혼자 남음)";
                return;
            }

            Result.Matched = true;
            Program.AddInRoom();
            long roomStart = Stopwatch.GetTimestamp();

            // 7. 판 끝날 때까지 100ms마다 아무 방향으로 이동
            long gameLimit = Environment.TickCount64 + GAME_TIMEOUT_SECONDS * 1000L;
            while (!_gameEnd.Task.IsCompleted && !_closed && Environment.TickCount64 < gameLimit)
            {
                int dx = Random.Shared.Next(-1, 2);
                int dy = Random.Shared.Next(-1, 2);
                SendUdp($"{UdpPacket.MOVE}|{_myId}|{++_moveSeq}|{dx}|{dy}");
                await Task.Delay(MOVE_MS);
            }

            Result.RoomSeconds = Stopwatch.GetElapsedTime(roomStart).TotalSeconds;
            Result.StateCount = Volatile.Read(ref _stateCount);

            if (_gameEnd.Task.IsCompleted)
            {
                Result.GotGameEnd = true;
                Program.AddGameEnd();
            }
            else
            {
                Result.Error = _closed ? "판 중에 서버가 끊음" : "판이 안 끝남";
            }
        }

        // 요청 보내고 그 응답 종류가 올 때까지 기다림. times가 있으면 걸린 시간(ms)을 넣음
        // DB를 쓰는 요청이라 앞 요청과 DB_GAP_MS 이상 띄움 (안 띄우면 서버가 TooFast)
        private async Task<T?> RequestAsync<T>(PacketBase packet, int resType, List<double>? times) where T : class
        {
            long wait = DB_GAP_MS - (Environment.TickCount64 - _lastDbAt);
            if (wait > 0) await Task.Delay((int)wait);
            _lastDbAt = Environment.TickCount64;

            var tcs = new TaskCompletionSource<(string Json, long At)>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waits[resType] = tcs;

            long start = Stopwatch.GetTimestamp();
            await PacketHelper.SendAsync(_tcp, packet);

            Task done = await Task.WhenAny(tcs.Task, Task.Delay(RESPONSE_TIMEOUT_MS));
            _waits.TryRemove(resType, out _);
            if (done != tcs.Task) return null;

            (string json, long at) = tcs.Task.Result;

            // 받기 작업이 받은 순간까지 (봇 쪽에서 기다린 시간은 빼려고 받은 시각을 씀)
            times?.Add(Stopwatch.GetElapsedTime(start, at).TotalMilliseconds);
            return JsonConvert.DeserializeObject<T>(json);
        }

        private async Task ReceiveTcpAsync()
        {
            try
            {
                while (!_closed)
                {
                    string? json = await PacketHelper.ReceiveAsync(_tcp);
                    if (json == null) break;

                    long at = Stopwatch.GetTimestamp();
                    int type = JsonConvert.DeserializeObject<PacketBase>(json)?.Type ?? 0;

                    // 기다리던 응답이면 넘겨 줌
                    if (_waits.TryGetValue(type, out var tcs))
                    {
                        tcs.TrySetResult((json, at));
                        continue;
                    }

                    switch (type)
                    {
                        case PacketType.MATCHED:
                            _inRoom = true;
                            SendUdp($"{UdpPacket.HELLO}|{_myId}");   // UDP 주소 등록
                            _matched.TrySetResult();
                            break;

                        case PacketType.GAME_START:
                            SendUdp($"{UdpPacket.HELLO}|{_myId}");   // UDP는 잃어버릴 수 있어서 한 번 더
                            break;

                        case PacketType.GAME_END:
                            _inRoom = false;
                            _gameEnd.TrySetResult();
                            break;

                        // 그 밖(아이템, 킬, 부활, 방 사람)은 봇이 쓸 일 없음
                    }
                }
            }
            catch (Exception)
            {
                // 끊김은 아래에서 표시
            }

            _closed = true;
        }

        // STATE만 셈 (서버가 틱마다 보내는지 확인용)
        private async Task ReceiveUdpAsync()
        {
            byte[] buffer = new byte[UDP_BUFFER_SIZE];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);

            try
            {
                while (!_closed)
                {
                    SocketReceiveFromResult r = await _udp.ReceiveFromAsync(buffer, SocketFlags.None, any);
                    if (!_inRoom) continue;

                    string msg = Encoding.UTF8.GetString(buffer, 0, r.ReceivedBytes);
                    if (msg.StartsWith(UdpPacket.STATE + "|")) Interlocked.Increment(ref _stateCount);
                }
            }
            catch (Exception)
            {
                // 닫으면 여기로 옴
            }
        }

        private void SendUdp(string text)
        {
            try
            {
                _udp.SendTo(Encoding.UTF8.GetBytes(text), _serverUdp);
            }
            catch (Exception)
            {
                // 닫힌 뒤면 무시
            }
        }

        private void Close()
        {
            _closed = true;
            try { _tcp.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            _tcp.Close();
            _udp.Close();
        }
    }
}
