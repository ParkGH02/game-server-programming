namespace FishGame.Server
{
    // 판 안의 한 사람 (판마다 새로 만듦)
    // GameLoop 틱 스레드만 읽고 씀
    public class Player
    {
        public ClientSession Session { get; }
        public int Id => Session.Id;

        public int X { get; set; }
        public int Y { get; set; }
        public int Score { get; set; }

        public int LastSeq { get; set; }    // 마지막으로 처리한 MOVE 번호
        public int StepWait { get; set; }   // 다음 걸음까지 남은 틱

        public Player(ClientSession session, int x, int y)
        {
            Session = session;
            X = x;
            Y = y;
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