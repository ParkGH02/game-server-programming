using System;

namespace FishGame.Server
{
    // 판 안의 한 사람 (판마다 새로 만듦)
    // GameLoop 틱 스레드만 읽고 씀
    public class Player
    {
        public const int RADIUS_STEP = 50;   // 이 점수마다 반지름 1칸
        public const int MAX_RADIUS = 5;

        public ClientSession Session { get; }
        public int Id => Session.Id;

        public int X { get; set; }
        public int Y { get; set; }
        public int Score { get; set; }
        public int ItemsEaten { get; set; }   // 전적용

        public int LastSeq { get; set; }    // 마지막으로 처리한 MOVE 번호
        public int StepWait { get; set; }   // 다음 걸음까지 남은 틱

        // 덩치: 점수가 클수록 넓게 닿음 (0점이면 같은 칸만)
        public int Radius => Math.Min(MAX_RADIUS, Score / RADIUS_STEP);

        public Player(ClientSession session, int x, int y)
        {
            Session = session;
            X = x;
            Y = y;
        }

        // (x, y)가 내 덩치(원) 안에 있나
        public bool CanReach(int x, int y)
        {
            int dx = x - X;
            int dy = y - Y;
            return dx * dx + dy * dy <= Radius * Radius;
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