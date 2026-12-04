using System;

namespace FishGame.Server
{
    // 판 안의 한 사람 (판마다 새로 만듦)
    // GameLoop 틱 스레드만 읽고 씀
    public class Player
    {
        public const int RADIUS_STEP = 50;      // 이 점수마다 반지름 1칸
        public const int MAX_RADIUS = 5;
        public const double BODY_EXTRA = 0.5;   // 0점이어도 자기 칸만큼(반지름 0.5)은 몸이 있음

        public ClientSession Session { get; }
        public int Id => Session.Id;

        public int X { get; set; }
        public int Y { get; set; }
        public int Score { get; set; }

        // 전적용 (9단계에서 저장)
        public int ItemsEaten { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int BestScore { get; set; }   // 이번 판 최고 점수 (죽기 전 최대 점수)

        public int LastSeq { get; set; }    // 마지막으로 처리한 MOVE 번호
        public int StepWait { get; set; }   // 다음 걸음까지 남은 틱

        // 죽음 (죽어 있는 동안은 못 움직이고, 못 먹고, STATE에 안 나옴)
        public bool IsDead { get; set; }
        public DateTime RespawnAt { get; set; }
        public DateTime SafeUntil { get; set; }   // 이 시각까지 무적 (부활 직후)

        // 덩치: 점수가 클수록 넓게 닿음 (0점이면 같은 칸만)
        public int Radius => Math.Min(MAX_RADIUS, Score / RADIUS_STEP);

        // 몸 반지름 (잡아먹기 판정용)
        public double BodyRadius => Radius + BODY_EXTRA;

        public Player(ClientSession session, int x, int y)
        {
            Session = session;
            X = x;
            Y = y;
        }

        // 점수 올리기 (최고 점수도 같이)
        public void AddScore(int amount)
        {
            Score += amount;
            if (Score > BestScore) BestScore = Score;
        }

        // (x, y)가 내 덩치(원) 안에 있나
        public bool CanReach(int x, int y)
        {
            int dx = x - X;
            int dy = y - Y;
            return dx * dx + dy * dy <= Radius * Radius;
        }

        // 내 몸이 other의 몸을 얼마나 덮나 (0 ~ 1)
        // 원 두 개가 겹친 넓이 / other 몸 넓이
        public double CoverRatio(Player other)
        {
            double r1 = BodyRadius;
            double r2 = other.BodyRadius;
            double dx = other.X - X;
            double dy = other.Y - Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            double otherArea = Math.PI * r2 * r2;

            // 1. 안 닿음
            if (d >= r1 + r2) return 0;

            // 2. 한쪽이 다른 쪽 안에 통째로 들어감 -> 겹친 넓이 = 작은 원 넓이
            if (d <= Math.Abs(r1 - r2))
            {
                double small = Math.Min(r1, r2);
                return Math.PI * small * small / otherArea;
            }

            // 3. 일부만 겹침 -> 렌즈 모양 넓이 공식
            double part1 = r1 * r1 * Math.Acos((d * d + r1 * r1 - r2 * r2) / (2 * d * r1));
            double part2 = r2 * r2 * Math.Acos((d * d + r2 * r2 - r1 * r1) / (2 * d * r2));
            double part3 = 0.5 * Math.Sqrt((-d + r1 + r2) * (d + r1 - r2) * (d - r1 + r2) * (d + r1 + r2));

            return (part1 + part2 - part3) / otherArea;
        }
    }

    // MOVE 하나 (UdpServer가 만들어서 세션 큐에 넣음)
    public class MoveInput
    {
        public int Seq { get; set; }
        public int Dx { get; set; }
        public int Dy { get; set; }
    }
}