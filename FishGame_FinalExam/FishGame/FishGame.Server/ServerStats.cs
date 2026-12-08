using System;
using System.Collections.Generic;

namespace FishGame.Server
{
    // 서버 통계 (틱 처리 시간)
    // 방마다 틱 스레드가 따로라 여러 스레드가 동시에 더함 -> lock
    // [통계] 줄을 찍을 때 지난번 이후 값을 꺼내고 0으로 (TakeTicks)
    public static class ServerStats
    {
        private static readonly object _lock = new();
        private static long _tickCount;
        private static double _tickTotalMs;
        private static double _tickMaxMs;

        // 틱 하나 끝날 때 (GameLoop)
        public static void AddTick(double ms)
        {
            lock (_lock)
            {
                _tickCount++;
                _tickTotalMs += ms;
                if (ms > _tickMaxMs) _tickMaxMs = ms;
            }
        }

        // 지난번 이후 틱 수, 평균, 최대 (꺼내면서 0으로)
        public static (long Count, double AvgMs, double MaxMs) TakeTicks()
        {
            lock (_lock)
            {
                double avg = _tickCount > 0 ? _tickTotalMs / _tickCount : 0;
                var result = (_tickCount, avg, _tickMaxMs);

                _tickCount = 0;
                _tickTotalMs = 0;
                _tickMaxMs = 0;
                return result;
            }
        }

        // [통계] 한 줄 (서버 창 명령 stats, 일정 시간마다)
        public static void Print()
        {
            GameServer server = GameServer.Instance;
            (long count, double avg, double max) = TakeTicks();

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[통계] 접속 {server.SessionCount} | 로그인 {server.LoggedInSessions().Count} | " +
                $"방 {server.Matchmaker.RoomCount} | 매칭 대기 {server.Matchmaker.WaitingCount} | " +
                $"저장 대기 {server.Saves.Pending} | 파일 대기 {server.Saves.FileCount} | " +
                $"틱 {count}번 평균 {avg:0.00}ms 최대 {max:0.00}ms");
            Console.ResetColor();
        }
    }
}
