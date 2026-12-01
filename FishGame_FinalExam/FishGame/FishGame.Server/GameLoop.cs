using System;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // 방 하나의 판 진행 (방마다 하나)
    // 흐름: 33ms마다 Tick -> 대기 끝나면 시작 -> 시간 끝나면 Matchmaker에 판 끝 알림
    // 시작, 끝 시각은 만들 때 정해 둠 -> 다른 스레드가 남은 시간을 읽어도 안전
    public class GameLoop
    {
        public const int TICK_MS = 33;
        public const int WAIT_SECONDS = 3;
        public const int DEFAULT_ROUND_SECONDS = 180;

        // 판 길이. 서버 실행 인자 --round 로 바꿈 (테스트용)
        public static int RoundSeconds { get; set; } = DEFAULT_ROUND_SECONDS;

        private readonly Room _room;
        private readonly DateTime _startAt;   // 대기 끝 = 판 시작
        private readonly DateTime _endAt;

        private bool _started = false;
        private volatile bool _stopped = false;

        public GameLoop(Room room)
        {
            _room = room;
            _startAt = DateTime.UtcNow.AddSeconds(WAIT_SECONDS);
            _endAt = _startAt.AddSeconds(RoundSeconds);
        }

        public void Start()
        {
            _ = RunAsync();
        }

        public void Stop()
        {
            _stopped = true;
        }

        // 지금 기준 GAME_START (진행 중에 들어온 사람도 남은 시간이 맞게)
        public GameStartPacket MakeStartPacket()
        {
            DateTime now = DateTime.UtcNow;
            DateTime from = now > _startAt ? now : _startAt;

            return new GameStartPacket
            {
                Wait = SecondsBetween(now, _startAt),
                Remain = SecondsBetween(from, _endAt),
            };
        }

        private async Task RunAsync()
        {
            try
            {
                while (!_stopped)
                {
                    Tick();
                    await Task.Delay(TICK_MS);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[오류] {_room.Id}번 방 GameLoop : {ex.Message}");
            }
        }

        private void Tick()
        {
            DateTime now = DateTime.UtcNow;

            // 1. 대기 중이면 시작 시각까지 아무것도 안 함
            if (!_started)
            {
                if (now < _startAt) return;

                _started = true;
                Console.WriteLine($"[판] {_room.Id}번 방 시작 | {RoundSeconds}초");
            }

            // 2. 진행 (이동, 아이템, 잡아먹기는 5~7단계)

            // 3. 시간 끝
            if (now >= _endAt)
            {
                _stopped = true;
                GameServer.Instance.Matchmaker.EndRoom(_room, EndReason.TimeOver);
            }
        }

        // from부터 to까지 남은 초 (올림, 지났으면 0)
        private static int SecondsBetween(DateTime from, DateTime to)
        {
            double sec = (to - from).TotalSeconds;
            return sec > 0 ? (int)Math.Ceiling(sec) : 0;
        }
    }
}