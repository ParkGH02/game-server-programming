namespace FishGame.Server
{
    // TCP 패킷 번호
    // 1~9 요청, 11~19 응답(요청+10), 20번대 방, 30번대 판 진행, 40번대 판 안 사건, 50번대 전적
    public static class PacketType
    {
        // 요청
        public const int LOGIN = 1;
        public const int REGISTER = 2;
        public const int CHECK_NICKNAME = 3;   // 사용 가능한지만 확인
        public const int CONFIRM_NICKNAME = 4;
        public const int MATCH_REQ = 5;
        public const int DROP_IN = 6;
        public const int HISTORY_REQ = 7;   // 전체 전적 요청
        public const int MATCH_CANCEL = 8;

        // 응답
        public const int LOGIN_RES = 11;
        public const int REGISTER_RES = 12;
        public const int CHECK_NICKNAME_RES = 13;
        public const int CONFIRM_NICKNAME_RES = 14;
        public const int MATCH_RES = 15;
        public const int DROP_IN_RES = 16;
        public const int HISTORY_RES = 17;
        public const int MATCH_CANCEL_RES = 18;

        // 방
        public const int MATCHED = 20;
        public const int ROOM_JOIN = 21;   // 난입 포함
        public const int ROOM_LEAVE = 22;

        // 판 진행
        public const int GAME_START = 30;
        public const int GAME_END = 31;

        // 판 안 사건
        public const int ITEM_TAKEN = 40;
        public const int KILL = 41;
        public const int RESPAWN = 42;
        public const int SCORE = 43;

        // 전적
        public const int HISTORY = 50;      // 방금 끝난 판 1개
    }

    // 모든 패킷의 공통 부분. 받을 때 Type만 먼저 읽어서 종류를 고름
    public class PacketBase
    {
        public int Type { get; set; }
    }

    // 나머지 패킷 클래스는 그 기능을 만드는 단계에서 추가
}