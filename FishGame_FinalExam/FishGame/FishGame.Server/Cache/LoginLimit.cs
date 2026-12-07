using System;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace FishGame.Server
{
    // 로그인 실패 횟수 제한 (비번을 하나씩 대입해 보는 공격 막기)
    //   키 fish:loginfail:{아이디} / 값 틀린 횟수 / 마지막으로 틀린 뒤 5분이 지나면 저절로 사라짐
    //   5번 틀리면 5분 동안 그 아이디로 로그인 못 함 (맞는 비번이어도)
    //
    //   Redis 명령                  C#
    //   INCR 키 (1 늘리고 새 값)    StringIncrementAsync
    //   EXPIRE 키 300               KeyExpireAsync
    //   GET 키 / TTL 키             StringGetAsync / KeyTimeToLiveAsync
    //   DEL 키 (성공하면 0으로)     KeyDelete
    //
    // 왜 Redis? 잃어도 되는 숫자(잃으면 횟수가 0부터 다시)이고, 저절로 사라지는 시간(EX)을 Redis가 대신 챙겨 줌
    //   서버가 여러 대여도 횟수를 같이 셈
    // Redis가 죽으면 횟수 제한만 꺼지고 로그인은 그대로 (예외는 여기서 다 잡음)
    public static class LoginLimit
    {
        public const string KEY_PREFIX = "fish:loginfail:";
        public const int MAX_FAILS = 5;
        public const int BLOCK_SECONDS = 300;

        private static readonly TimeSpan BLOCK_TIME = TimeSpan.FromSeconds(BLOCK_SECONDS);

        // 아이디는 로그인 형식 검사(영어, 숫자, _)를 통과한 것만 들어옴
        public static string Key(string loginId)
        {
            return KEY_PREFIX + loginId;
        }

        // 막힌 아이디인가 -> 남은 초 (안 막혔거나 Redis가 없으면 0)
        public static async Task<int> BlockedSecondsAsync(string loginId)
        {
            if (!RedisStore.IsAvailable) return 0;

            try
            {
                IDatabase db = RedisStore.Db0;

                RedisValue value = await db.StringGetAsync(Key(loginId));
                if (value.IsNull || (int)value < MAX_FAILS) return 0;

                TimeSpan? left = await db.KeyTimeToLiveAsync(Key(loginId));
                return Math.Max(1, (int)(left?.TotalSeconds ?? BLOCK_SECONDS));
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.WriteLine($"[로그인] 실패 횟수 확인 못 함 ({ex.GetType().Name}) : 제한 없이 진행");
                return 0;
            }
        }

        // 틀림 하나 더하기 -> 지금까지 틀린 횟수 (Redis가 없으면 0)
        // 틀릴 때마다 5분을 새로 (마지막으로 틀린 뒤 5분)
        public static async Task<int> AddFailAsync(string loginId)
        {
            if (!RedisStore.IsAvailable) return 0;

            try
            {
                IDatabase db = RedisStore.Db0;

                long fails = await db.StringIncrementAsync(Key(loginId));
                await db.KeyExpireAsync(Key(loginId), BLOCK_TIME);
                return (int)fails;
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.WriteLine($"[로그인] 실패 횟수 저장 못 함 ({ex.GetType().Name})");
                return 0;
            }
        }

        // 로그인 성공 -> 횟수 지우기 (기다리지 않음)
        public static void Reset(string loginId)
        {
            if (!RedisStore.IsAvailable) return;

            try
            {
                RedisStore.Db0.KeyDelete(Key(loginId), CommandFlags.FireAndForget);
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                // 못 지워도 5분 뒤 저절로 사라짐
                Console.WriteLine($"[로그인] 실패 횟수 지우기 못 함 ({ex.GetType().Name})");
            }
        }
    }
}
