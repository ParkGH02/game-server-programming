using System;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace FishGame.Server
{
    // Redis 연결 담당 (랭킹, 접속 중 목록, 중복 로그인)
    // MySQL은 쓸 때마다 열고 닫지만, Redis는 ConnectionMultiplexer 하나를 서버 전체가 같이 씀
    //   여러 쓰레드의 명령을 한 줄로 세워 보내고, 돌아온 답을 순서대로 짝지어 돌려줌
    // 원본은 MySQL, Redis는 빠른 사본 -> Redis가 죽어도 게임은 계속
    // abortConnect=false -> 처음에 못 붙어도 예외 없이 뒤에서 계속 다시 붙으려고 함
    //   그래서 못 붙어도 mux를 버리지 않음 -> Redis가 나중에 켜지면 서버 재시작 없이 붙음
    public static class RedisStore
    {
        private const int CONNECT_TIMEOUT_MS = 3000;

        private static ConnectionMultiplexer? _mux;

        // 지금 붙어 있나 (끊기면 false, 다시 붙으면 true)
        public static bool IsAvailable => _mux != null && _mux.IsConnected;

        // 명령 보내는 창구 (가벼워서 쓸 때마다 받아도 됨)
        public static IDatabase Db0 => _mux!.GetDatabase();

        // 끊겼다가 다시 붙었을 때 (랭킹을 MySQL에서 다시 채우려고)
        public static event Action? Reconnected;

        // 서버 시작 때 한 번: 연결 -> 끊김/재연결 로그 걸기 -> PING
        public static async Task ConnectAsync()
        {
            if (Db.RedisConfig.Length == 0)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[Redis] dbsettings.json에 \"Redis\" 없음 : Redis 없이 시작");
                Console.ResetColor();
                return;
            }

            try
            {
                // 1. 연결 (못 붙어도 예외 없이 돌아옴)
                ConnectionMultiplexer mux = await ConnectionMultiplexer.ConnectAsync(
                    $"{Db.RedisConfig},connectTimeout={CONNECT_TIMEOUT_MS},abortConnect=false");

                // 2. 못 붙었어도 저장해 둠 (뒤에서 계속 다시 붙으려고 함)
                HookEvents(mux);
                _mux = mux;

                if (!mux.IsConnected)
                {
                    Console.ForegroundColor = ConsoleColor.Yellow;
                    Console.WriteLine($"[Redis] 지금은 연결 안 됨 ({Db.RedisConfig}) : 게임은 그대로");
                    Console.WriteLine("        -> 서비스(Redis)를 켜면 서버 재시작 없이 다시 붙음");
                    Console.ResetColor();
                    return;
                }

                // 3. 왕복 시간 재기
                TimeSpan ping = await mux.GetDatabase().PingAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Redis] 연결 성공 : {Db.RedisConfig} (PING {ping.TotalMilliseconds:0.0}ms)");
                Console.ResetColor();
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException || ex is ArgumentException)
            {
                // ArgumentException = 설정 문자열이 잘못됨
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Redis] 연결 실패 ({ex.GetType().Name}) {ex.Message}");
                Console.WriteLine("        Redis 없이 시작 (게임은 그대로)");
                Console.ResetColor();
            }
        }

        // 서버 끌 때: 보내기만 하고 답을 안 기다린 명령(FireAndForget)까지 다 보내고 닫기
        public static async Task CloseAsync()
        {
            if (_mux == null) return;

            await _mux.CloseAsync(allowCommandsToComplete: true);
            _mux = null;
        }

        // 끊김, 다시 붙음을 로그로
        // mux 안에는 연결이 2개(명령용 Interactive, 구독용 Subscription) -> 명령용만 찍음 (안 그러면 두 번씩 찍힘)
        private static void HookEvents(ConnectionMultiplexer mux)
        {
            mux.ConnectionFailed += (_, e) =>
            {
                if (e.ConnectionType != ConnectionType.Interactive) return;

                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Redis] 연결 끊김 ({e.FailureType}) : 게임은 그대로");
                Console.ResetColor();
            };

            mux.ConnectionRestored += (_, e) =>
            {
                if (e.ConnectionType != ConnectionType.Interactive) return;

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("[Redis] 다시 연결됨");
                Console.ResetColor();
                Reconnected?.Invoke();
            };
        }
    }
}