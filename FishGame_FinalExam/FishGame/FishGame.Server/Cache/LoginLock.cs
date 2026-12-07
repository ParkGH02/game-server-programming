using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace FishGame.Server
{
    // 중복 로그인 막기 (Redis 잠금)
    //   키 fish:login:{DB 번호} / 값 "서버번호:세션번호" / 60초 뒤 자동으로 사라짐
    //
    //   Redis 명령                                  C#
    //   SET 키 값 NX EX 60 (없을 때만 넣기)         LockTake
    //   값이 내 것일 때만 EXPIRE 60 (연장)          LockExtend
    //   값이 내 것일 때만 DEL (풀기)                LockRelease
    //
    // 이 서버 안에서는 GameServer._online(메모리)이 먼저 막음. Redis는 서버가 여러 대일 때 다른 서버까지 막으려고
    //   예) 서버 A에 fish1 로그인 중 -> 서버 B로 fish1 로그인 -> B의 메모리엔 없지만 Redis 키가 있어서 막힘
    // 60초(EX): 서버가 갑자기 죽으면 Disconnect가 안 불려서 키가 남음 -> 60초 뒤 저절로 풀려서 다시 로그인 가능
    //   대신 살아 있는 동안은 20초마다 연장 (RunRefreshAsync)
    // 내 것일 때만 풀기: 풀기 전에 다른 세션이 다시 잡았을 수 있음 -> 값(서버번호:세션번호)이 같을 때만 지움
    // Redis가 죽으면 메모리로만 막음 (이 서버 안의 중복은 그대로 막힘). 게임은 그대로
    public static class LoginLock
    {
        public const string KEY_PREFIX = "fish:login:";
        private const int TTL_SECONDS = 60;
        private const int REFRESH_MS = 20000;   // 연장 간격 (TTL의 1/3)

        private static readonly TimeSpan TTL = TimeSpan.FromSeconds(TTL_SECONDS);

        // 이 서버 번호 (켤 때마다 새로). 값에 넣어서 어느 서버의 어느 세션이 잡았는지 구분
        public static readonly string ServerId = Guid.NewGuid().ToString("N").Substring(0, 8);

        public enum Result
        {
            Taken,     // 잡음
            Busy,      // 다른 곳에서 로그인 중 -> 막기
            NoRedis,   // Redis가 없어서 못 확인 -> 메모리로만 막음
        }

        public static string Key(int dbId)
        {
            return KEY_PREFIX + dbId;
        }

        private static string Value(int sessionId)
        {
            return $"{ServerId}:{sessionId}";
        }

        // 로그인 때: 잡기 (SET NX EX)
        public static async Task<Result> TryTakeAsync(int dbId, int sessionId)
        {
            if (!RedisStore.IsAvailable) return Result.NoRedis;

            try
            {
                bool taken = await RedisStore.Db0.LockTakeAsync(Key(dbId), Value(sessionId), TTL);
                return taken ? Result.Taken : Result.Busy;
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.WriteLine($"[로그인] Redis 잠금 확인 실패 ({ex.GetType().Name}) -> 메모리로만 막음");
                return Result.NoRedis;
            }
        }

        // 나갈 때: 내 것일 때만 풀기 (Disconnect에서 불림 -> 기다리지 않음)
        public static void Release(int dbId, int sessionId)
        {
            if (!RedisStore.IsAvailable) return;

            try
            {
                RedisStore.Db0.LockRelease(Key(dbId), Value(sessionId), CommandFlags.FireAndForget);
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                // 못 풀어도 60초 뒤 저절로 풀림
                Console.WriteLine($"[로그인] Redis 잠금 풀기 실패 ({ex.GetType().Name}) : 60초 뒤 저절로 풀림");
            }
        }

        // 지금 로그인 중인 사람 전원 연장. 키가 없어졌으면(Redis 재시작, 끊긴 사이 만료) 다시 잡기 -> 다시 잡은 수
        private static async Task<int> RefreshAllAsync()
        {
            IDatabase db = RedisStore.Db0;
            int retaken = 0;

            foreach (ClientSession s in GameServer.Instance.LoggedInSessions())
            {
                // 1. 내 것이면 60초 연장
                if (await db.LockExtendAsync(Key(s.DbId), Value(s.Id), TTL)) continue;

                // 2. 키가 없어졌으면 다시 잡기
                if (await db.LockTakeAsync(Key(s.DbId), Value(s.Id), TTL))
                {
                    retaken++;
                    continue;
                }

                // 3. 그사이 다른 곳(다른 서버)이 잡음 -> 알리기만
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[로그인] {s.LoginId} 잠금을 다른 곳에서 잡고 있음");
                Console.ResetColor();
            }

            return retaken;
        }

        // 20초마다 연장 (서버 시작 때 한 번 띄움). 예외는 안에서 다 잡음 (새면 조용히 죽음)
        public static async Task RunRefreshAsync()
        {
            while (true)
            {
                await Task.Delay(REFRESH_MS);
                if (!RedisStore.IsAvailable) continue;

                try
                {
                    await RefreshAllAsync();
                }
                catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
                {
                    Console.WriteLine($"[로그인] 잠금 연장 실패 ({ex.GetType().Name}) : 다음에 다시");
                }
            }
        }

        // Redis 다시 연결 때: 바로 다시 잡기 (20초 기다리지 않게)
        public static async Task SyncAsync(string why)
        {
            if (!RedisStore.IsAvailable) return;

            try
            {
                int count = GameServer.Instance.LoggedInSessions().Count;
                int retaken = await RefreshAllAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[로그인] Redis 잠금 {count}명 확인, 다시 잡은 {retaken}명 ({why})");
                Console.ResetColor();
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.WriteLine($"[로그인] 잠금 다시 잡기 실패 ({ex.GetType().Name}) : 20초 뒤 다시");
            }
        }

        // 서버 명령 locks : 로그인 중인 사람마다 Redis 키의 값과 남은 시간
        public static async Task PrintAsync()
        {
            Console.WriteLine($"  -- 로그인 잠금 (이 서버 번호 {ServerId}) --");

            List<ClientSession> sessions = GameServer.Instance.LoggedInSessions();
            if (sessions.Count == 0)
            {
                Console.WriteLine("  로그인한 사람 없음");
                return;
            }

            if (!RedisStore.IsAvailable)
            {
                Console.WriteLine("  Redis 연결 안 됨 (메모리로만 막는 중)");
                return;
            }

            try
            {
                IDatabase db = RedisStore.Db0;

                foreach (ClientSession s in sessions)
                {
                    RedisValue value = await db.StringGetAsync(Key(s.DbId));
                    TimeSpan? left = await db.KeyTimeToLiveAsync(Key(s.DbId));

                    string text = value.IsNull ? "없음" : $"{value} (남은 {left?.TotalSeconds ?? 0:0}초)";
                    Console.WriteLine($"  {Key(s.DbId)}  {s.LoginId} 세션 {s.Id} -> {text}");
                }
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.WriteLine($"  Redis에서 못 읽음 ({ex.GetType().Name})");
            }
        }
    }
}
