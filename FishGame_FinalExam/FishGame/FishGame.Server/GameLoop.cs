using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // 방 하나의 판 진행 (방마다 하나)
    // 틱 순서: 들어오고 나간 사람 반영 -> (대기 중이면 위치만 알림) -> 걸음 -> 시간 끝 확인 -> STATE 알리기
    // 판 안 사람(_players)은 이 틱 스레드만 건드림. 다른 스레드는 큐에 넣기만 -> lock 없음
    public class GameLoop
    {
        public const int TICK_MS = 33;
        public const int WAIT_SECONDS = 3;
        public const int DEFAULT_ROUND_SECONDS = 180;

        public const int MAP_WIDTH = 40;
        public const int MAP_HEIGHT = 20;
        public const int STEP_TICKS = 3;   // 3틱(약 100ms)에 한 칸. 클라 이동 쿨타임과 맞춤

        // 판 길이. 서버 실행 인자 --round 로 바꿈 (테스트용)
        public static int RoundSeconds { get; set; } = DEFAULT_ROUND_SECONDS;

        private readonly Room _room;
        private readonly DateTime _startAt;   // 대기 끝 = 판 시작
        private readonly DateTime _endAt;

        private bool _started = false;
        private volatile bool _stopped = false;

        // 판 안 사람 (틱 스레드만 씀)
        private readonly Dictionary<int, Player> _players = new();

        // 다른 스레드(Matchmaker)가 넣고 틱이 꺼내서 반영
        private readonly ConcurrentQueue<ClientSession> _joins = new();
        private readonly ConcurrentQueue<ClientSession> _leaves = new();

        private readonly Random _random = new();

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

        // 방에 들어옴 / 나감 (Matchmaker lock 안에서 불림 -> 큐에만 넣고 다음 틱에 반영)
        public void AddPlayer(ClientSession session)
        {
            _joins.Enqueue(session);
        }

        public void RemovePlayer(ClientSession session)
        {
            _leaves.Enqueue(session);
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

            // 1. 들어오고 나간 사람 반영
            ApplyJoinLeave();

            // 2. 대기 중: 입력은 버리고 위치만 알림
            if (!_started)
            {
                if (now < _startAt)
                {
                    DropInputs();
                    SendState();
                    return;
                }

                _started = true;
                Console.WriteLine($"[판] {_room.Id}번 방 시작 | {RoundSeconds}초");
            }

            // 3. 걸음 (아이템, 잡아먹기는 6~7단계)
            MovePlayers();

            // 4. 시간 끝
            if (now >= _endAt)
            {
                _stopped = true;
                GameServer.Instance.Matchmaker.EndRoom(_room, EndReason.TimeOver);
                return;
            }

            // 5. 알리기
            SendState();
        }

        private void ApplyJoinLeave()
        {
            while (_joins.TryDequeue(out ClientSession? s))
            {
                s.MoveQueue.Clear();   // 지난 판에서 남은 입력은 버림
                _players[s.Id] = new Player(s, _random.Next(MAP_WIDTH), _random.Next(MAP_HEIGHT));
            }

            while (_leaves.TryDequeue(out ClientSession? s))
            {
                _players.Remove(s.Id);
            }
        }

        private void DropInputs()
        {
            foreach (Player p in _players.Values)
            {
                p.Session.MoveQueue.Clear();
            }
        }

        // 사람마다 걸음 쿨타임이 0일 때만 입력 하나 꺼내서 한 칸
        // while로 다 꺼내면 입력을 빨리 보낼수록 빨라짐(속도핵) -> if 두 개로 틱당 최대 하나
        private void MovePlayers()
        {
            foreach (Player p in _players.Values)
            {
                if (p.StepWait > 0)
                {
                    p.StepWait--;
                    continue;
                }

                if (!p.Session.MoveQueue.TryDequeue(out MoveInput? input)) continue;

                // 이미 처리한 번호 이하는 버림 (UDP는 순서가 바뀌거나 두 번 올 수 있음)
                if (input.Seq <= p.LastSeq) continue;
                p.LastSeq = input.Seq;

                p.X = Math.Clamp(p.X + input.Dx, 0, MAP_WIDTH - 1);
                p.Y = Math.Clamp(p.Y + input.Dy, 0, MAP_HEIGHT - 1);
                p.StepWait = STEP_TICKS - 1;
            }
        }

        // STATE|AckSeq|id,x,y,점수|...
        // 뒷부분은 모두 같아서 한 번만 만들고, AckSeq만 사람마다 다르게
        private void SendState()
        {
            string body = string.Join("|", _players.Values.Select(p => $"{p.Id},{p.X},{p.Y},{p.Score}"));

            foreach (Player p in _players.Values)
            {
                IPEndPoint? target = p.Session.UdpEndPoint;
                if (target == null) continue;   // 아직 HELLO 안 보냄

                GameServer.Instance.Udp.Send(target, $"{UdpPacket.STATE}|{p.LastSeq}|{body}");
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