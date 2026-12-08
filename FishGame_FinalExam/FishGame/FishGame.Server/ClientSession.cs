using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MySqlConnector;
using Newtonsoft.Json;
using StackExchange.Redis;

namespace FishGame.Server
{
    // 접속한 사람 1명 담당
    // 흐름: RunAsync에서 패킷 받기 반복 -> HandlePacketAsync로 종류별 처리 -> 끊기면 Disconnect
    public class ClientSession
    {
        // 입력 길이 제한
        private const int LOGIN_ID_MIN = 4;
        private const int LOGIN_ID_MAX = 20;   // players.login_id VARCHAR(20)
        private const int PASSWORD_MIN = 4;
        private const int PASSWORD_MAX = 64;
        private const int NICKNAME_MIN = 2;
        private const int NICKNAME_MAX = 12;   // players.nickname VARCHAR(12)
        private const int HISTORY_COUNT = 5;   // 전적에서 보여 줄 최근 판 수
        private const int RANK_COUNT = 10;     // 랭킹에서 보여 줄 사람 수

        // 요청 도배 막기
        // 1. 패킷 수 : 1초에 MAX_PACKETS_PER_SEC개까지. 넘는 건 처리 안 함. 넘은 초가 FLOOD_KICK_COUNT번 쌓이면 끊음
        // 2. DB 요청 : 로그인, 가입, 닉네임, 전적, 랭킹, 접속 중은 DB_COOLDOWN_MS에 1번까지. 더 빠르면 TooFast
        //    (T 한 번 = Redis 3번 또는 MySQL 3번이라 1번보다 엄격하게)
        // 이동은 UDP라 여기 안 들어옴 (UDP는 사람별 큐 MAX_PENDING개로 막음)
        private const int MAX_PACKETS_PER_SEC = 10;
        private const int FLOOD_KICK_COUNT = 3;
        private const int DB_COOLDOWN_MS = 500;

        public int Id { get; }   // 게임 안 번호 (세션 번호). STATE, 방, 패킷에 이 번호를 씀

        // 로그인 정보 (로그인 전에는 비어 있음)
        public bool IsLoggedIn { get; private set; }
        public int DbId { get; private set; }                // players.player_id (클라에 안 보냄)
        public string LoginId { get; private set; } = "";
        public string Nickname { get; private set; } = "";   // 빈 문자열이면 아직 없음
        public bool HasNickname => Nickname.Length > 0;

        // 들어가 있는 방 (없으면 null). Room이 넣고 뺌
        public Room? Room { get; set; }

        // UDP: UdpServer가 넣고 GameLoop가 씀
        public IPAddress RemoteIp { get; }                          // TCP로 접속한 IP (출처 검사용)
        public IPEndPoint? UdpEndPoint { get; set; }                // HELLO로 등록한 UDP 주소
        public ConcurrentQueue<MoveInput> MoveQueue { get; } = new();

        private readonly Socket _socket;
        private int _closed = 0;   // 1이면 이미 끊음

        public bool IsClosed => _closed == 1;

        // 접속 시각, 마지막으로 뭔가 보낸 시각 (Environment.TickCount64, ms). 접속 정리에서 씀
        // _lastActive는 TCP 받기와 UDP 받기 두 곳에서 써서 Interlocked
        private readonly long _connectedAt = Environment.TickCount64;
        private long _lastActive = Environment.TickCount64;

        public long ConnectedSeconds => (Environment.TickCount64 - _connectedAt) / 1000;
        public long IdleSeconds => (Environment.TickCount64 - Interlocked.Read(ref _lastActive)) / 1000;

        // 도배 검사용 (RunAsync 한 곳에서만 써서 lock 없음)
        private long _floodWindowStart = 0;   // 지금 세고 있는 1초가 시작된 시각
        private int _floodCount = 0;          // 그 1초 동안 받은 패킷 수
        private int _floodStrikes = 0;        // 한도를 넘은 초가 몇 번이었나
        private long _lastDbRequest = 0;      // 마지막 DB 요청 시각

        public ClientSession(int id, Socket socket)
        {
            Id = id;
            _socket = socket;
            RemoteIp = ((IPEndPoint)socket.RemoteEndPoint!).Address;
        }

        // 뭔가 받았음 (TCP 패킷, 검사 통과한 UDP)
        public void Touch()
        {
            Interlocked.Exchange(ref _lastActive, Environment.TickCount64);
        }

        public async Task RunAsync()
        {
            try
            {
                while (!IsClosed)   // 서버가 끊었으면(Kick) 그만
                {
                    string? json = await PacketHelper.ReceiveAsync(_socket);
                    if (json == null) break;   // 상대가 끊었거나 이상한 패킷

                    Touch();

                    // 도배면 처리 안 함 (너무 심하면 이 안에서 끊김)
                    if (IsFlooding()) continue;

                    await HandlePacketAsync(json);
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // 클라 창을 그냥 닫는 등 갑자기 끊긴 경우. 정상 퇴장으로 봄
            }
            catch (Exception ex) when (IsClosed && (ex is SocketException || ex is ObjectDisposedException))
            {
                // 서버가 먼저 소켓을 닫은 경우 (quit 등). 받던 중이라 예외가 나는데 정상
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

            // 로그인 전에는 로그인, 가입만 받음
            if (!IsLoggedIn && type != PacketType.LOGIN && type != PacketType.REGISTER)
            {
                Console.WriteLine($"[경고] 세션 {Id} : 로그인 전 패킷 무시 (Type {type})");
                return;
            }

            // DB를 쓰는 요청은 0.5초에 1번까지
            if (UsesDb(type))
            {
                long now = Environment.TickCount64;
                if (now - _lastDbRequest < DB_COOLDOWN_MS)
                {
                    await SendFailAsync(ResponseTypeOf(type), ResultCode.TooFast);
                    return;
                }
                _lastDbRequest = now;
            }

            switch (type)
            {
                case PacketType.LOGIN:
                    await HandleLoginAsync(json);
                    break;

                case PacketType.REGISTER:
                    await HandleRegisterAsync(json);
                    break;

                case PacketType.CHECK_NICKNAME:
                    await HandleCheckNicknameAsync(json);
                    break;

                case PacketType.CONFIRM_NICKNAME:
                    await HandleConfirmNicknameAsync(json);
                    break;

                case PacketType.MATCH_REQ:
                    // 방, 등수표가 닉네임으로 돌아가서 닉네임부터
                    if (!HasNickname)
                    {
                        await SendFailAsync(PacketType.MATCH_RES, ResultCode.NicknameRequired);
                        break;
                    }
                    GameServer.Instance.Matchmaker.Request(this);
                    break;

                case PacketType.DROP_IN:
                    if (!HasNickname)
                    {
                        await SendFailAsync(PacketType.DROP_IN_RES, ResultCode.NicknameRequired);
                        break;
                    }
                    DropInPacket? drop = JsonConvert.DeserializeObject<DropInPacket>(json);
                    GameServer.Instance.Matchmaker.DropIn(this, drop?.TargetNickname ?? "");
                    break;

                case PacketType.HISTORY_REQ:
                    await HandleHistoryAsync();
                    break;

                case PacketType.RANKING_REQ:
                    await HandleRankingAsync();
                    break;

                case PacketType.ONLINE_REQ:
                    await HandleOnlineAsync();
                    break;

                default:
                    Console.WriteLine($"[수신] 세션 {Id} : Type {type} (아직 처리 안 함)");
                    break;
            }
        }

        // 가입: 형식 검사 -> 비번 해시 -> INSERT (같은 아이디면 1062 -> IdAlreadyExists)
        private async Task HandleRegisterAsync(string json)
        {
            RegisterPacket? req = JsonConvert.DeserializeObject<RegisterPacket>(json);
            var res = new ResponsePacket { Type = PacketType.REGISTER_RES };

            string loginId = req?.LoginId.Trim() ?? "";
            string password = req?.Password ?? "";

            // 1. 검사
            if (IsLoggedIn)
            {
                res.Code = ResultCode.AlreadyLoggedIn;
            }
            else if (!IsValidLoginId(loginId) || !IsValidPassword(password))
            {
                res.Code = ResultCode.IdOrPasswordInvalid;
            }
            else if (Db.ConnectionString.Length == 0)
            {
                res.Code = ResultCode.DbUnavailable;   // dbsettings.json이 없음
            }
            else
            {
                // 2. 저장 (아이디 중복은 미리 찾지 않고 DB UNIQUE가 판단)
                try
                {
                    int dbId = await PlayerRepository.CreateAsync(loginId, PasswordHasher.Hash(password));

                    res.Result = true;
                    res.Code = ResultCode.Ok;
                    Console.WriteLine($"[가입] {loginId} (DB 번호 {dbId})");
                }
                catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
                {
                    res.Code = ResultCode.IdAlreadyExists;
                }
                catch (MySqlException ex)
                {
                    res.Code = ResultCode.DbUnavailable;
                    Console.WriteLine($"[DB] 가입 실패 ({ex.Number}) {ex.Message}");
                }
            }

            // 3. 응답
            await SendAsync(res);
        }

        // 로그인: 형식 -> 실패 횟수 -> 아이디로 찾기 -> 비번 확인 -> 같은 계정 중복 확인(메모리, Redis 잠금) -> 로그인 상태로 -> 접속 시각
        private async Task HandleLoginAsync(string json)
        {
            LoginPacket? req = JsonConvert.DeserializeObject<LoginPacket>(json);
            var res = new LoginResPacket();

            string loginId = req?.LoginId.Trim() ?? "";
            string password = req?.Password ?? "";
            LoginLock.Result lockResult = LoginLock.Result.NoRedis;
            int blockedSeconds = 0;

            // 1. 검사
            if (IsLoggedIn)
            {
                res.Code = ResultCode.AlreadyLoggedIn;
            }
            else if (Db.ConnectionString.Length == 0)
            {
                res.Code = ResultCode.DbUnavailable;
            }
            // 아이디 형식이 틀리면 그런 계정은 없음 -> DB까지 안 가고 같은 코드로
            else if (!IsValidLoginId(loginId))
            {
                res.Code = ResultCode.WrongIdOrPassword;
            }
            // 5번 틀려서 막힌 아이디 (Redis, 맞는 비번이어도 막음)
            else if ((blockedSeconds = await LoginLimit.BlockedSecondsAsync(loginId)) > 0)
            {
                res.Code = ResultCode.TooManyAttempts;
                Console.WriteLine($"[로그인] {loginId} : {LoginLimit.MAX_FAILS}번 틀려서 막힘 (남은 {blockedSeconds}초)");
            }
            else
            {
                try
                {
                    // 2. 아이디로 찾기 + 비번 확인 (아이디 없음, 비번 틀림을 같은 코드로)
                    PlayerRecord? player = await PlayerRepository.FindByLoginIdAsync(loginId);

                    if (player == null || !PasswordHasher.Verify(password, player.PasswordHash))
                    {
                        res.Code = ResultCode.WrongIdOrPassword;

                        // 틀린 횟수 +1 (없는 아이디도 셈 -> 어떤 아이디가 있는지 알아내기 어렵게)
                        int fails = await LoginLimit.AddFailAsync(loginId);
                        if (fails > 0) Console.WriteLine($"[로그인] {loginId} : 비번 틀림 ({fails}/{LoginLimit.MAX_FAILS})");
                    }
                    // 3. 같은 계정이 이 서버의 다른 창에서 로그인 중인지 (메모리, 확인과 넣기를 한 번에)
                    else if (!GameServer.Instance.TryAddOnline(player.Id, Id))
                    {
                        res.Code = ResultCode.AlreadyLoggedIn;
                    }
                    // 4. 다른 서버에서 로그인 중인지 (Redis 잠금). 막히면 3에서 넣은 것도 빼기
                    else if ((lockResult = await LoginLock.TryTakeAsync(player.Id, Id)) == LoginLock.Result.Busy)
                    {
                        GameServer.Instance.RemoveOnline(player.Id, Id);
                        res.Code = ResultCode.AlreadyLoggedIn;
                        Console.WriteLine($"[로그인] {player.LoginId} : 다른 곳에서 로그인 중 (Redis {LoginLock.Key(player.Id)})");
                    }
                    else
                    {
                        // 5. 로그인 상태로
                        IsLoggedIn = true;
                        DbId = player.Id;
                        LoginId = player.LoginId;
                        Nickname = player.Nickname ?? "";

                        res.Result = true;
                        res.Code = ResultCode.Ok;
                        res.PlayerId = Id;
                        res.Nickname = player.Nickname;
                    }
                }
                catch (MySqlException ex)
                {
                    res.Code = ResultCode.DbUnavailable;
                    Console.WriteLine($"[DB] 로그인 실패 ({ex.Number}) {ex.Message}");
                }
            }

            await SendAsync(res);
            if (!res.Result) return;

            // 성공했으니 틀린 횟수 지우기 (기다리지 않음)
            LoginLimit.Reset(LoginId);

            string nick = HasNickname ? Nickname : "없음";
            string lockText = lockResult == LoginLock.Result.Taken ? "Redis 잠금" : "메모리만";
            Console.WriteLine($"[로그인] 세션 {Id} : {LoginId} (DB 번호 {DbId}, 닉네임 {nick}, {lockText})");

            // Redis 접속표 (닉네임 없으면 안 넣음, 기다리지 않음)
            PresenceCache.SetOnline(Nickname);

            // 6. 접속 시각 (실패해도 로그인은 그대로)
            try
            {
                await PlayerRepository.TouchLoginAsync(DbId);
            }
            catch (MySqlException ex)
            {
                Console.WriteLine($"[DB] 접속 시각 기록 실패 ({ex.Number})");
            }
        }

        // 닉네임 확인: 형식 -> 누가 쓰고 있나 (정하지는 않음)
        private async Task HandleCheckNicknameAsync(string json)
        {
            NicknamePacket? req = JsonConvert.DeserializeObject<NicknamePacket>(json);
            var res = new ResponsePacket { Type = PacketType.CHECK_NICKNAME_RES };

            string nickname = req?.Nickname.Trim() ?? "";

            if (!IsValidNickname(nickname))
            {
                res.Code = ResultCode.NicknameInvalid;
            }
            else
            {
                try
                {
                    bool taken = await PlayerRepository.NicknameExistsAsync(nickname);

                    res.Result = !taken;
                    res.Code = taken ? ResultCode.NicknameTaken : ResultCode.Ok;
                }
                catch (MySqlException ex)
                {
                    res.Code = ResultCode.DbUnavailable;
                    Console.WriteLine($"[DB] 닉네임 확인 실패 ({ex.Number}) {ex.Message}");
                }
            }

            await SendAsync(res);
        }

        // 닉네임 확정: 형식 -> UPDATE (아직 없을 때만, 같은 닉네임이면 1062 -> NicknameTaken)
        private async Task HandleConfirmNicknameAsync(string json)
        {
            NicknamePacket? req = JsonConvert.DeserializeObject<NicknamePacket>(json);
            var res = new ResponsePacket { Type = PacketType.CONFIRM_NICKNAME_RES };

            string nickname = req?.Nickname.Trim() ?? "";

            if (HasNickname)
            {
                res.Code = ResultCode.Unknown;   // 닉네임은 한 번만 정함
            }
            else if (!IsValidNickname(nickname))
            {
                res.Code = ResultCode.NicknameInvalid;
            }
            else
            {
                // 확인(CHECK)과 확정 사이에 누가 가져갈 수 있어서 여기서도 1062를 잡음
                try
                {
                    if (await PlayerRepository.SetNicknameAsync(DbId, nickname))
                    {
                        Nickname = nickname;

                        res.Result = true;
                        res.Code = ResultCode.Ok;
                        Console.WriteLine($"[닉네임] 세션 {Id} : {LoginId} -> {Nickname}");
                        PresenceCache.SetOnline(Nickname);
                    }
                    else
                    {
                        res.Code = ResultCode.Unknown;   // 바뀐 줄 없음 (DB에는 이미 닉네임이 있었음)
                    }
                }
                catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
                {
                    res.Code = ResultCode.NicknameTaken;
                }
                catch (MySqlException ex)
                {
                    res.Code = ResultCode.DbUnavailable;
                    Console.WriteLine($"[DB] 닉네임 저장 실패 ({ex.Number}) {ex.Message}");
                }
            }

            await SendAsync(res);
        }

        // 내 전적: 누적(players) + 최근 판(game_records + games) -> HISTORY_RES
        private async Task HandleHistoryAsync()
        {
            var res = new HistoryResPacket();

            try
            {
                // 1. 누적
                PlayerStats? stats = await HistoryRepository.FindStatsAsync(DbId);
                if (stats != null)
                {
                    res.PlayCount = stats.PlayCount;
                    res.BestScore = stats.BestScore;
                    res.TotalKills = stats.TotalKills;
                    res.TotalDeaths = stats.TotalDeaths;
                    res.TotalItems = stats.TotalItems;
                }

                // 2. 최근 판 (최신순)
                List<HistoryLine> recent = await HistoryRepository.FindRecentAsync(DbId, HISTORY_COUNT);
                res.Games = string.Join("|", recent.Select(h =>
                    $"{h.Gid},{h.EndedAt:MM-dd HH:mm},{h.Ranking},{h.Players},{h.FinalScore},{h.Kills},{h.Deaths},{h.ItemsEaten}"));

                res.Result = true;
                res.Code = ResultCode.Ok;
            }
            catch (MySqlException ex)
            {
                res.Code = ResultCode.DbUnavailable;
                Console.WriteLine($"[DB] 전적 조회 실패 ({ex.Number}) {ex.Message}");
            }

            await SendAsync(res);
        }

        // 전체 랭킹: TOP 10 + 내 순위
        // Redis(빠른 사본) 먼저. 끊겼거나 실패하면 MySQL(원본)에서 같은 모양으로 -> Redis가 죽어도 랭킹은 보임
        private async Task HandleRankingAsync()
        {
            var res = new RankingResPacket();

            // 1. Redis
            if (RedisStore.IsAvailable)
            {
                try
                {
                    List<RankRow> top = await RankingCache.TopAsync(RANK_COUNT);
                    RankRow? me = await RankingCache.FindMeAsync(Nickname);
                    long total = await RankingCache.CountAsync();

                    FillRanking(res, top, me, total, "Redis");
                }
                catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
                {
                    Console.WriteLine($"[랭킹] Redis에서 못 읽음 ({ex.GetType().Name}) -> MySQL에서 읽음");
                }
            }

            // 2. MySQL (Redis가 끊겼거나 위에서 실패)
            if (!res.Result)
            {
                try
                {
                    List<RankRow> top = await RankingRepository.TopAsync(RANK_COUNT);
                    RankRow? me = await RankingRepository.FindMeAsync(Nickname);
                    long total = await RankingRepository.CountAsync();

                    FillRanking(res, top, me, total, "MySQL");
                }
                catch (MySqlException ex)
                {
                    res.Code = ResultCode.DbUnavailable;
                    Console.WriteLine($"[DB] 랭킹 조회 실패 ({ex.Number}) {ex.Message}");
                }
            }

            await SendAsync(res);
        }

        // 접속 중 목록: Redis(사본) 먼저, 끊겼거나 실패하면 서버 메모리(원본)에서
        private async Task HandleOnlineAsync()
        {
            var res = new OnlineResPacket();
            List<PresenceCache.Entry>? list = null;

            // 1. Redis
            if (RedisStore.IsAvailable)
            {
                try
                {
                    list = await PresenceCache.ListAsync();
                    res.Source = "Redis";
                }
                catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
                {
                    Console.WriteLine($"[접속표] Redis에서 못 읽음 ({ex.GetType().Name}) -> 메모리에서 읽음");
                }
            }

            // 2. 메모리 (Redis가 끊겼거나 위에서 실패)
            if (list == null)
            {
                list = GameServer.Instance.OnlineList();
                res.Source = "메모리";
            }

            res.Users = string.Join("|", list.Select(e => $"{e.Nickname},{e.RoomId}"));
            res.Result = true;
            res.Code = ResultCode.Ok;

            await SendAsync(res);
        }

        // 랭킹 결과를 패킷에 담기 (Redis, MySQL 같은 모양)
        private static void FillRanking(RankingResPacket res, List<RankRow> top, RankRow? me, long total, string source)
        {
            res.Top = string.Join("|", top.Select(r => $"{r.Rank},{r.Nickname},{r.Score}"));
            res.MyRank = me?.Rank ?? 0;
            res.MyScore = me?.Score ?? 0;
            res.Total = total;
            res.Source = source;

            res.Result = true;
            res.Code = ResultCode.Ok;
        }

        // 1초에 받은 패킷 수 세기. 한도를 넘었으면 true (그 패킷은 처리 안 함)
        // 1초 창(window)마다 새로 셈. 한도를 넘은 초가 FLOOD_KICK_COUNT번이면 끊음
        private bool IsFlooding()
        {
            long now = Environment.TickCount64;

            // 1초가 지났으면 새로 세기
            if (now - _floodWindowStart >= 1000)
            {
                _floodWindowStart = now;
                _floodCount = 0;
            }

            _floodCount++;
            if (_floodCount <= MAX_PACKETS_PER_SEC) return false;

            // 이번 1초에서 처음 넘었을 때만 경고 + 횟수 +1 (넘은 패킷마다 찍으면 로그가 도배됨)
            if (_floodCount == MAX_PACKETS_PER_SEC + 1)
            {
                _floodStrikes++;
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[도배] 세션 {Id} ({WhoText()}) : 1초에 {MAX_PACKETS_PER_SEC}개 넘음 -> 무시 ({_floodStrikes}/{FLOOD_KICK_COUNT})");
                Console.ResetColor();

                if (_floodStrikes >= FLOOD_KICK_COUNT)
                {
                    Kick($"도배 {FLOOD_KICK_COUNT}번");
                }
            }
            return true;
        }

        // DB(MySQL, Redis)를 쓰는 요청인가
        private static bool UsesDb(int type)
        {
            return type == PacketType.LOGIN || type == PacketType.REGISTER
                || type == PacketType.CHECK_NICKNAME || type == PacketType.CONFIRM_NICKNAME
                || type == PacketType.HISTORY_REQ || type == PacketType.RANKING_REQ
                || type == PacketType.ONLINE_REQ;
        }

        // 요청 번호 -> 응답 번호 (Packets.cs 규칙 : 1~9는 +10, 접속 중은 60 -> 61)
        private static int ResponseTypeOf(int type)
        {
            return type == PacketType.ONLINE_REQ ? PacketType.ONLINE_RES : type + 10;
        }

        // 서버가 끊기 (도배, 로그인 안 함, 오래 가만히). 이유를 남기고 Disconnect
        public void Kick(string why)
        {
            if (IsClosed) return;

            ServerStats.AddKick();
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"[정리] 세션 {Id} ({WhoText()}) : {why} -> 끊음");
            Console.ResetColor();

            Disconnect();
        }

        // 로그에 찍을 이름 (로그인 전 / 닉네임 / 아이디)
        private string WhoText()
        {
            return !IsLoggedIn ? "로그인 전" : (HasNickname ? Nickname : LoginId);
        }

        // 아이디: 4~20자, 영어, 숫자, _ 만
        private static bool IsValidLoginId(string loginId)
        {
            if (loginId.Length < LOGIN_ID_MIN || loginId.Length > LOGIN_ID_MAX) return false;
            return loginId.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        }

        // 비번: 4~64자
        private static bool IsValidPassword(string password)
        {
            return password.Length >= PASSWORD_MIN && password.Length <= PASSWORD_MAX;
        }

        // 닉네임: 2~12자, 한글(가~힣, ㄱ~ㅣ), 영어, 숫자, _ 만 (허용 목록)
        // 막을 것을 고르지 않고 허용할 것만 정함 -> 띄어쓰기, , |(방 목록, 등수표를 나누는 글자),
        // 눈에 안 보이는 제어 문자(콘솔 색을 바꾸는 ESC 등, 로그 인젝션)가 한꺼번에 막힘
        private static bool IsValidNickname(string nickname)
        {
            if (nickname.Length < NICKNAME_MIN || nickname.Length > NICKNAME_MAX) return false;
            return nickname.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'
                                  || (c >= '가' && c <= '힣')
                                  || (c >= 'ㄱ' && c <= 'ㅣ'));
        }

        // 실패 응답 하나 보내기 (Result false + 이유)
        private Task SendFailAsync(int type, ResultCode code)
        {
            return SendAsync(new ResponsePacket { Type = type, Code = code });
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

            // 로그인 중 표에서 빼기 (같은 계정으로 다시 로그인할 수 있게)
            if (IsLoggedIn) GameServer.Instance.RemoveOnline(DbId, Id);

            // Redis 잠금 풀기 (내 것일 때만, 기다리지 않음)
            if (IsLoggedIn) LoginLock.Release(DbId, Id);

            // Redis 접속표에서 빼기 (기다리지 않음)
            if (IsLoggedIn) PresenceCache.SetOffline(Nickname);

            Console.WriteLine($"[퇴장] 세션 {Id} ({WhoText()}) | 현재 {GameServer.Instance.SessionCount}명");
        }
    }
}