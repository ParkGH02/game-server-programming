using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // 방 하나의 판 진행 (방마다 하나)
    // 틱 순서: 들어오고 나간 사람 반영 -> 아이템 채우기 -> (대기 중이면 위치만 알림)
    //          -> 걸음 -> 먹기 -> 잡아먹기 -> 부활 -> 목표 점수, 시간 끝 확인 -> STATE, ITEMS 알리기
    // 판 안 사람(_players), 아이템(_items)은 이 틱 스레드만 건드림. 다른 스레드는 큐에 넣기만 -> lock 없음
    // 판 안 사건(아이템, 잡아먹기, 부활, 1등 바뀜, 난입, 나감)은 _events에 모아 두고, 판이 끝나면 MongoDB 판 로그로 저장
    public class GameLoop
    {
        public const int TICK_MS = 33;
        private const int MAX_BEHIND_TICKS = 5;   // 이만큼 넘게 밀리면 따라잡기 포기
        public const int WAIT_SECONDS = 3;
        public const int DEFAULT_ROUND_SECONDS = 180;
        public const int DEFAULT_GOAL_SCORE = 300;

        public const int MAP_WIDTH = 40;
        public const int MAP_HEIGHT = 20;
        public const int STEP_TICKS = 3;   // 3틱(약 100ms)에 한 칸. 클라 이동 쿨타임과 맞춤

        public const int MAX_ITEMS = 15;   // 맵에 항상 깔려 있는 아이템 수
        public const int ITEM_SCORE = 10;
        public const double KILL_COVER = 0.3;   // 30% 이상 덮으면 잡아먹음
        public const int KILL_SCORE = 30;       // 잡아먹으면 얻는 점수 (고정)
        public const int RESPAWN_SECONDS = 5;
        public const int SAFE_SECONDS = 3;      // 부활 뒤 무적
        public const int DEAD_SCORE = 0;        // 죽으면 점수 0으로

        // 판 길이, 목표 점수. 서버 실행 인자 --round, --goal 로 바꿈 (테스트용)
        public static int RoundSeconds { get; set; } = DEFAULT_ROUND_SECONDS;
        public static int GoalScore { get; set; } = DEFAULT_GOAL_SCORE;

        private readonly Room _room;
        private readonly DateTime _startAt;   // 대기 끝 = 판 시작
        private readonly DateTime _endAt;

        private bool _started = false;
        private volatile bool _stopped = false;
        private volatile bool _endRequested = false;   // 서버 종료 때 다른 스레드가 켬 -> 다음 틱에서 끝냄

        // 판 안 사람, 아이템 (틱 스레드만 씀)
        private readonly Dictionary<int, Player> _players = new();
        private readonly Dictionary<int, Item> _items = new();
        private int _nextItemId = 0;

        // 다른 스레드(Matchmaker)가 넣고 틱이 꺼내서 반영
        private readonly ConcurrentQueue<ClientSession> _joins = new();
        private readonly ConcurrentQueue<ClientSession> _leaves = new();

        private readonly Random _random = new();

        // 판 안 사건 (틱 스레드만 씀). 판이 끝나면 Room.End가 GameRecord에 넘김
        private readonly List<LogEvent> _events = new();
        private int _leaderId = 0;   // 지금 1등 (게임 안 번호, 0이면 없음)

        public GameLoop(Room room)
        {
            _room = room;
            _startAt = DateTime.UtcNow.AddSeconds(WAIT_SECONDS);
            _endAt = _startAt.AddSeconds(RoundSeconds);
        }

        // 판 시작 시각 (대기 끝, 내 PC 시각). 결과 저장용 (DB created_at도 PC 시각이라 맞춤)
        public DateTime StartedAt => _startAt.ToLocalTime();

        public void Start()
        {
            _ = RunAsync();
        }

        public void Stop()
        {
            _stopped = true;
        }

        // 판 시작했나 (대기 3초가 끝났나). 시작 전에 끝나면 저장 안 함
        public bool HasStarted => _started;

        // 서버 종료: 다른 스레드(서버 창)에서 부름 -> 표시만 하고 다음 틱에서 틱 스레드가 끝냄
        // 바로 End를 부르면 틱 스레드와 동시에 점수를 읽고 써서 꼬임
        public void RequestEnd()
        {
            _endRequested = true;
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

        // 판 안 사건 (Room.End에서 씀. 판이 끝난 뒤라 더 안 바뀜)
        public List<LogEvent> Events => _events;

        // 점수 높은 순 (Room.End에서 씀. Room.End는 EndRoom을 거쳐 틱 스레드에서 불림)
        public List<Player> GetRanking()
        {
            return _players.Values.OrderByDescending(p => p.Score).ToList();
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

        // 고정 간격 루프 : "다음 틱 시각"을 33ms씩 더해 두고 그때까지만 기다림
        // 처음에는 Tick() 뒤에 Task.Delay(33)로 쉬었는데, 윈도우 타이머가 약 15.6ms 단위로만 깨워서
        // 실제로는 45ms쯤 쉼 -> 1초에 22번만 돌았음 (부하 테스트 STATE 초당 21.8번으로 발견)
        // 다음 틱 시각 기준으로 기다리면 늦게 깬 다음 틱은 덜 기다려서 평균이 33ms(초당 30번)에 맞춰짐
        private async Task RunAsync()
        {
            var clock = Stopwatch.StartNew();
            double nextAt = 0;   // 다음 틱 시각 (clock 기준 ms)

            try
            {
                while (!_stopped)
                {
                    // 틱 처리 시간 재기 (기다리는 시간은 빼고). 33ms를 넘으면 다음 틱이 밀림 -> 경고
                    var sw = Stopwatch.StartNew();
                    Tick();
                    sw.Stop();

                    double ms = sw.Elapsed.TotalMilliseconds;
                    ServerStats.AddTick(ms);
                    if (ms > TICK_MS)
                    {
                        Console.ForegroundColor = ConsoleColor.Yellow;
                        Console.WriteLine($"[틱] {_room.Id}번 방 틱이 {ms:0.0}ms 걸림 (기준 {TICK_MS}ms)");
                        Console.ResetColor();
                    }

                    nextAt += TICK_MS;
                    double wait = nextAt - clock.Elapsed.TotalMilliseconds;

                    if (wait > 0)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(wait));
                    }
                    else if (wait < -TICK_MS * MAX_BEHIND_TICKS)
                    {
                        // 너무 밀렸으면(서버가 잠깐 멈춤 등) 따라잡지 말고 지금부터 다시 셈 (틱이 몰아서 돌지 않게)
                        nextAt = clock.Elapsed.TotalMilliseconds;
                    }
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

            // 1. 들어오고 나간 사람 반영, 아이템 채우기 (대기 중에도 보이게)
            ApplyJoinLeave();
            FillItems();

            // 서버 종료 요청이 왔으면 지금 점수로 끝냄
            if (_endRequested)
            {
                End(EndReason.ServerStop);
                return;
            }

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
                Console.WriteLine($"[판] {_room.Id}번 방 시작 | {RoundSeconds}초, 목표 {GoalScore}점");
            }

            // 3. 걸음 -> 먹기 -> 잡아먹기 -> 부활 -> 1등 바뀜 확인
            MovePlayers();
            EatItems();
            CheckKills(now);
            RespawnPlayers(now);
            CheckLeader();

            // 4. 끝 확인: 목표 점수 먼저, 그다음 시간
            if (_players.Values.Any(p => p.Score >= GoalScore))
            {
                End(EndReason.ScoreReached);
                return;
            }

            if (now >= _endAt)
            {
                End(EndReason.TimeOver);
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
                (int x, int y) = RandomCell();
                _players[s.Id] = new Player(s, x, y);

                // 판 진행 중에 들어온 사람만 사건으로 (처음 모인 사람은 판 시작 전)
                if (_started) AddEvent("join", s.Nickname, x: x, y: y);
            }

            while (_leaves.TryDequeue(out ClientSession? s))
            {
                if (_players.Remove(s.Id) && _started) AddEvent("leave", s.Nickname);
            }
        }

        // 모자란 만큼 무작위 자리에 새 아이템
        private void FillItems()
        {
            while (_items.Count < MAX_ITEMS)
            {
                _nextItemId++;
                (int x, int y) = RandomCell();
                _items[_nextItemId] = new Item(_nextItemId, x, y);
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
                // 죽어 있으면 입력은 버림
                if (p.IsDead)
                {
                    p.Session.MoveQueue.Clear();
                    continue;
                }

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

        // 덩치 안에 들어온 아이템 먹기. 같은 틱에 둘이 닿으면 먼저 확인한 사람이 가져감
        private void EatItems()
        {
            foreach (Player p in _players.Values)
            {
                if (p.IsDead) continue;

                foreach (Item item in _items.Values.ToList())
                {
                    if (!p.CanReach(item.X, item.Y)) continue;

                    _items.Remove(item.Id);
                    p.AddScore(ITEM_SCORE);
                    p.ItemsEaten++;

                    SendToAll(new ItemTakenPacket
                    {
                        ItemId = item.Id,
                        PlayerId = p.Id,
                        Score = p.Score,
                    });

                    AddEvent("item", p.Session.Nickname, x: item.X, y: item.Y, score: p.Score);
                    Console.WriteLine($"[판] {_room.Id}번 방 : {p.Session.Nickname} 아이템 먹음 | {p.Score}점");
                }
            }
        }

        // 살아 있는 두 사람씩 비교: 점수 높은 쪽 몸이 낮은 쪽 몸을 KILL_COVER 이상 덮으면 잡아먹음
        private void CheckKills(DateTime now)
        {
            List<Player> alive = _players.Values.Where(p => !p.IsDead).ToList();

            for (int i = 0; i < alive.Count; i++)
            {
                for (int j = i + 1; j < alive.Count; j++)
                {
                    Player a = alive[i];
                    Player b = alive[j];

                    // 이번 틱에 앞에서 이미 죽었으면 넘김
                    if (a.IsDead || b.IsDead) continue;

                    // 같은 점수면 서로 못 먹음
                    if (a.Score == b.Score) continue;

                    Player big = a.Score > b.Score ? a : b;
                    Player small = big == a ? b : a;

                    // 부활 직후 무적이면 못 먹음
                    if (now < small.SafeUntil) continue;

                    double cover = big.CoverRatio(small);
                    if (cover < KILL_COVER) continue;

                    Kill(big, small, cover, now);
                }
            }
        }

        // 잡아먹기: 먹은 쪽 +KILL_SCORE -> 먹힌 쪽 0점, 죽음 -> 모두에게 KILL
        private void Kill(Player killer, Player dead, double cover, DateTime now)
        {
            killer.AddScore(KILL_SCORE);
            killer.Kills++;

            dead.Deaths++;
            dead.Score = DEAD_SCORE;
            dead.IsDead = true;
            dead.RespawnAt = now.AddSeconds(RESPAWN_SECONDS);
            dead.Session.MoveQueue.Clear();

            SendToAll(new KillPacket
            {
                KillerId = killer.Id,
                DeadId = dead.Id,
                Gained = KILL_SCORE,
            });

            AddEvent("kill", killer.Session.Nickname, target: dead.Session.Nickname,
                x: dead.X, y: dead.Y, score: killer.Score, cover: Math.Round(cover, 2));
            Console.WriteLine($"[판] {_room.Id}번 방 : {killer.Session.Nickname} -> {dead.Session.Nickname} 잡아먹음 | +{KILL_SCORE}점");
        }

        // 부활 시각이 된 사람: 무작위 자리에서 다시 시작 + SAFE_SECONDS 무적 -> 모두에게 RESPAWN
        private void RespawnPlayers(DateTime now)
        {
            foreach (Player p in _players.Values)
            {
                if (!p.IsDead || now < p.RespawnAt) continue;

                p.IsDead = false;
                p.SafeUntil = now.AddSeconds(SAFE_SECONDS);
                (p.X, p.Y) = RandomCell();
                p.StepWait = 0;
                p.Session.MoveQueue.Clear();

                SendToAll(new RespawnPacket
                {
                    PlayerId = p.Id,
                    X = p.X,
                    Y = p.Y,
                });

                AddEvent("respawn", p.Session.Nickname, x: p.X, y: p.Y);
                Console.WriteLine($"[판] {_room.Id}번 방 : {p.Session.Nickname} 부활 ({p.X},{p.Y}) | {SAFE_SECONDS}초 무적");
            }
        }

        // 1등이 바뀌었으면 사건으로 (점수 0이면 1등 아님, 같은 점수면 원래 1등 그대로)
        private void CheckLeader()
        {
            Player? top = _players.Values.OrderByDescending(p => p.Score).FirstOrDefault();
            if (top == null || top.Score == 0 || top.Id == _leaderId) return;

            // 원래 1등이 같은 점수로 아직 있으면 안 바뀜
            if (_players.TryGetValue(_leaderId, out Player? old) && old.Score >= top.Score) return;

            _leaderId = top.Id;
            AddEvent("lead", top.Session.Nickname, score: top.Score);
        }

        // 사건 하나 추가 (t = 판 시작부터 몇 초, 소수 첫째 자리)
        // 안 쓰는 칸은 null로 두면 문서에 안 들어감
        private void AddEvent(string type, string who, string? target = null,
            int? x = null, int? y = null, int? score = null, double? cover = null)
        {
            double t = Math.Round((DateTime.UtcNow - _startAt).TotalSeconds, 1);

            _events.Add(new LogEvent
            {
                T = t,
                Type = type,
                Who = who,
                Target = target,
                X = x,
                Y = y,
                Score = score,
                Cover = cover,
            });
        }

        // STATE|AckSeq|id,x,y,점수|... (살아 있는 사람만), ITEMS|아이템id,x,y|...
        // 뒷부분은 모두 같아서 한 번만 만들고, STATE는 AckSeq만 사람마다 다르게
        private void SendState()
        {
            string body = string.Join("|", _players.Values
                .Where(p => !p.IsDead)
                .Select(p => $"{p.Id},{p.X},{p.Y},{p.Score}"));
            string items = $"{UdpPacket.ITEMS}|" + string.Join("|", _items.Values.Select(i => $"{i.Id},{i.X},{i.Y}"));

            foreach (Player p in _players.Values)
            {
                IPEndPoint? target = p.Session.UdpEndPoint;
                if (target == null) continue;   // 아직 HELLO 안 보냄

                GameServer.Instance.Udp.Send(target, $"{UdpPacket.STATE}|{p.LastSeq}|{body}");
                GameServer.Instance.Udp.Send(target, items);
            }
        }

        // 판 안 사람 전체에게 TCP로 보내기 (Room.Broadcast는 다른 스레드 목록이라 틱에서는 이걸 씀)
        private void SendToAll(object packet)
        {
            foreach (Player p in _players.Values)
            {
                _ = p.Session.SendAsync(packet);
            }
        }

        // 판 끝은 Matchmaker를 거쳐서 (끝나는 순간 누가 들어오는 것 방지)
        private void End(EndReason reason)
        {
            _stopped = true;
            GameServer.Instance.Matchmaker.EndRoom(_room, reason);
        }

        // 맵 안 무작위 칸
        private (int X, int Y) RandomCell()
        {
            return (_random.Next(MAP_WIDTH), _random.Next(MAP_HEIGHT));
        }

        // from부터 to까지 남은 초 (올림, 지났으면 0)
        private static int SecondsBetween(DateTime from, DateTime to)
        {
            double sec = (to - from).TotalSeconds;
            return sec > 0 ? (int)Math.Ceiling(sec) : 0;
        }
    }
}