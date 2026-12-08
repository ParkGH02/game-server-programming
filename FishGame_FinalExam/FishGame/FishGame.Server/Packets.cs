namespace FishGame.Server
{
    // TCP 패킷 번호
    // 1~9 요청, 11~19 응답(요청+10), 20번대 방, 30번대 판 진행, 40번대 판 안 사건, 50번대 전적, 60번대 접속 중 목록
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
        public const int RANKING_REQ = 9;   // 전체 랭킹 요청

        // 응답
        public const int LOGIN_RES = 11;
        public const int REGISTER_RES = 12;
        public const int CHECK_NICKNAME_RES = 13;
        public const int CONFIRM_NICKNAME_RES = 14;
        public const int MATCH_RES = 15;
        public const int DROP_IN_RES = 16;
        public const int HISTORY_RES = 17;
        public const int MATCH_CANCEL_RES = 18;
        public const int RANKING_RES = 19;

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

        // 접속 중 목록 (1~9 요청 자리가 다 차서 60번대로. 요청 60, 응답 61)
        public const int ONLINE_REQ = 60;
        public const int ONLINE_RES = 61;
    }

    // 응답 결과
    public enum ResultCode
    {
        Ok = 0,

        WrongIdOrPassword = 10,
        IdAlreadyExists = 11,
        AlreadyLoggedIn = 12,
        IdOrPasswordInvalid = 13,   // 가입할 때 아이디나 비번 형식이 틀림
        TooManyAttempts = 14,       // 비번을 5번 틀려서 5분 동안 로그인 막힘
        TooFast = 15,               // DB를 쓰는 요청을 너무 빨리 다시 보냄 (0.5초에 1번까지)

        NicknameTaken = 20,
        NicknameInvalid = 21,   // 비었거나 너무 김
        NicknameRequired = 22,

        AlreadyMatching = 30,
        TargetOffline = 31,
        TargetNotInGame = 32,
        RoomFull = 33,

        DbUnavailable = 90,
        Unknown = 99,
    }

    // 판이 끝난 이유
    public enum EndReason
    {
        TimeOver = 0,
        ScoreReached = 1,   // 목표 점수 도달
        ServerStop = 2,     // 서버 종료 (quit, Ctrl+C). 그때까지 점수로 끝내고 저장
    }

    // 모든 패킷의 공통 부분. 받을 때 Type만 먼저 읽어서 종류를 고름
    public class PacketBase
    {
        public int Type { get; set; }
    }

    // 모든 응답의 공통 부분
    public class ResponsePacket : PacketBase
    {
        public bool Result { get; set; }
        public ResultCode Code { get; set; }
    }

    // 클라 -> 서버

    public class LoginPacket : PacketBase
    {
        public LoginPacket() { Type = PacketType.LOGIN; }
        public string LoginId { get; set; } = "";
        public string Password { get; set; } = "";
    }

    // 가입 (응답은 ResponsePacket, Type = REGISTER_RES)
    public class RegisterPacket : PacketBase
    {
        public RegisterPacket() { Type = PacketType.REGISTER; }
        public string LoginId { get; set; } = "";
        public string Password { get; set; } = "";
    }

    // 닉네임 확인 / 확정. Type은 보낼 때 CHECK_NICKNAME 또는 CONFIRM_NICKNAME으로 정함
    // (응답은 ResponsePacket, Type = CHECK_NICKNAME_RES 또는 CONFIRM_NICKNAME_RES)
    public class NicknamePacket : PacketBase
    {
        public string Nickname { get; set; } = "";
    }

    // 친구가 있는 방으로 들어가기 (응답은 ResponsePacket, Type = DROP_IN_RES)
    public class DropInPacket : PacketBase
    {
        public DropInPacket() { Type = PacketType.DROP_IN; }
        public string TargetNickname { get; set; } = "";
    }

    // 서버 -> 클라

    public class LoginResPacket : ResponsePacket
    {
        public LoginResPacket() { Type = PacketType.LOGIN_RES; }
        public int PlayerId { get; set; }       // 게임 안 번호 (세션 번호). DB 번호는 안 보냄
        public string? Nickname { get; set; }   // null이면 닉네임 아직 없음
    }

    // 내 전적 (요청은 PacketBase, Type = HISTORY_REQ)
    public class HistoryResPacket : ResponsePacket
    {
        public HistoryResPacket() { Type = PacketType.HISTORY_RES; }

        // 누적 (players)
        public int PlayCount { get; set; }
        public int BestScore { get; set; }
        public int TotalKills { get; set; }
        public int TotalDeaths { get; set; }
        public int TotalItems { get; set; }

        // 최근 판 (최신순) "판번호,끝난시각,순위,인원,점수,킬,데스,아이템|..."
        public string Games { get; set; } = "";
    }

    // 전체 랭킹 (요청은 PacketBase, Type = RANKING_REQ)
    public class RankingResPacket : ResponsePacket
    {
        public RankingResPacket() { Type = PacketType.RANKING_RES; }

        public string Top { get; set; } = "";      // "순위,닉네임,점수|..." 10등까지
        public int MyRank { get; set; }            // 0이면 랭킹에 없음 (아직 한 판도 안 함)
        public int MyScore { get; set; }
        public long Total { get; set; }            // 랭킹에 있는 사람 수
        public string Source { get; set; } = "";   // 어디서 읽었나 "Redis" / "MySQL" (테스트)
    }

    // 접속 중 목록 (요청은 PacketBase, Type = ONLINE_REQ)
    public class OnlineResPacket : ResponsePacket
    {
        public OnlineResPacket() { Type = PacketType.ONLINE_RES; }

        public string Users { get; set; } = "";    // "닉네임,방번호|..." 방번호 0 = 대기실
        public string Source { get; set; } = "";   // 어디서 읽었나 "Redis" / "메모리" (테스트)
    }

    // 방에 들어감 (나 포함 방 사람 전체)
    public class MatchedPacket : PacketBase
    {
        public MatchedPacket() { Type = PacketType.MATCHED; }
        public int RoomId { get; set; }
        public string Members { get; set; } = "";   // "id,닉네임|id,닉네임|..."
    }

    // 다른 사람이 방에 들어옴 / 나감. Type은 보낼 때 ROOM_JOIN 또는 ROOM_LEAVE로 정함
    public class RoomMemberPacket : PacketBase
    {
        public int PlayerId { get; set; }
        public string Nickname { get; set; } = "";
    }

    // 판 시작 안내. 진행 중에 들어온 사람은 Wait 0, Remain은 남은 시간
    public class GameStartPacket : PacketBase
    {
        public GameStartPacket() { Type = PacketType.GAME_START; }
        public int Wait { get; set; }     // 시작까지 남은 초
        public int Remain { get; set; }   // 판 끝까지 남은 초 (시작 뒤부터 셈)
    }

    // 판 끝
    public class GameEndPacket : PacketBase
    {
        public GameEndPacket() { Type = PacketType.GAME_END; }
        public EndReason Reason { get; set; }
        public string Winner { get; set; } = "";   // 1등 닉네임
        public int Score { get; set; }             // 1등 점수
        public string Board { get; set; } = "";    // "순위,닉네임,점수|..." 5등까지
    }

    // 누가 아이템을 먹음 (방 전체에게)
    public class ItemTakenPacket : PacketBase
    {
        public ItemTakenPacket() { Type = PacketType.ITEM_TAKEN; }
        public int ItemId { get; set; }
        public int PlayerId { get; set; }   // 먹은 사람
        public int Score { get; set; }      // 먹은 사람의 바뀐 점수
    }

    // 누가 누구를 잡아먹음 (방 전체에게)
    public class KillPacket : PacketBase
    {
        public KillPacket() { Type = PacketType.KILL; }
        public int KillerId { get; set; }
        public int DeadId { get; set; }
        public int Gained { get; set; }   // 먹은 쪽이 얻은 점수 (먹힌 쪽 점수)
    }

    // 죽었던 사람이 다시 나타남 (방 전체에게)
    public class RespawnPacket : PacketBase
    {
        public RespawnPacket() { Type = PacketType.RESPAWN; }
        public int PlayerId { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
    }

    // UDP 메시지 이름. UDP는 JSON 대신 | 로 나눈 문자열
    public static class UdpPacket
    {
        public const string HELLO = "HELLO";   // 클라 -> 서버 HELLO|id (내 UDP 주소 등록)
        public const string MOVE = "MOVE";     // 클라 -> 서버 MOVE|id|seq|dx|dy (dx, dy는 -1, 0, 1)
        public const string STATE = "STATE";   // 서버 -> 클라 STATE|AckSeq|id,x,y,점수|... (살아 있는 사람만)
        public const string ITEMS = "ITEMS";   // 서버 -> 클라 ITEMS|아이템id,x,y|... (맵 위 아이템 전체)
    }

    // 나머지 패킷 클래스는 그 기능을 만드는 단계에서 추가
}