using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FishGame.TestClient
{
    // 콘솔 테스트 클라이언트 (화면 쪽)
    // 화면: 위에 맵 + 이름표 + 키 안내, 아래에 색깔 로그, 맨 아래에 입력 줄
    //   맵 : 나 @ 초록, 남 1 2 3 빨강, 아이템 * 노랑, 덩치(먹는 범위) . (내 건 초록, 남 건 빨강)
    //   로그 : 나는 "나" 초록, 남은 "닉네임(맵 글자)" 빨강 -> 맵이랑 같은 규칙
    // 화면에 쓰는 건 그리기 작업(RenderLoopAsync) 하나뿐 -> 받기 스레드(TCP, UDP)는 데이터만 바꾸고 _dirty 표시
    // 글자를 입력받는 동안(아이디, 비번, 닉네임, 난입)은 그리기를 멈춤 (커서가 꼬이지 않게)
    // 네트워크, 패킷 처리는 Program.cs
    internal partial class Program
    {
        // 화면 줄 번호 (맵 테두리 포함 22줄 -> 이름표 2줄 -> 키 안내 -> 구분선 -> 로그 -> 입력 줄 -> 빈 줄)
        private const int PLATE_ROW = MAP_HEIGHT + 2;
        private const int HELP_ROW = PLATE_ROW + 2;
        private const int LOG_ROW = HELP_ROW + 2;
        private const int MIN_LOG_LINES = 6;
        private const int MIN_HEIGHT = LOG_ROW + MIN_LOG_LINES + 2;   // 입력 줄 + 맨 아래 빈 줄
        private const int MIN_WIDTH = MAP_WIDTH + 4;
        private const int RENDER_MS = 50;      // 바뀐 게 있으면 이 간격으로 그림
        private const int REFRESH_MS = 500;    // 바뀐 게 없어도 이 간격으로 다시 (무적 표시가 끝나는 것 등)
        private const int MAX_LOGS = 200;

        private const string HELP_TEXT = "L로그인 R가입 I다시 N닉네임 | M매칭 J난입 H전적 T랭킹 O접속 | WASD이동 P예측 G지연 Q종료";

        // 색
        private const ConsoleColor ME = ConsoleColor.Green;
        private const ConsoleColor ME_AREA = ConsoleColor.DarkGreen;
        private const ConsoleColor OTHER = ConsoleColor.Red;
        private const ConsoleColor OTHER_AREA = ConsoleColor.DarkRed;
        private const ConsoleColor ITEM = ConsoleColor.Yellow;
        private const ConsoleColor TEXT = ConsoleColor.Gray;
        private const ConsoleColor DIM = ConsoleColor.DarkGray;
        private const ConsoleColor INFO = ConsoleColor.Cyan;
        private const ConsoleColor HEAD = ConsoleColor.White;
        private const ConsoleColor GOOD = ConsoleColor.Green;
        private const ConsoleColor BAD = ConsoleColor.Red;

        // 로그 한 조각 (글자 + 색). 한 줄 = 조각 여러 개
        private readonly record struct Part(string Text, ConsoleColor Color);

        // 그리기 (화면에 쓰는 건 _screen 안에서만)
        private static readonly object _screen = new();
        private static volatile bool _dirty = true;
        private static volatile bool _typing = false;   // 입력받는 중이면 그리기 멈춤
        private static volatile bool _quit = false;
        private static int _lastWidth = 0;
        private static int _lastHeight = 0;

        private static readonly List<Part[]> _logs = new();   // 로그 줄 (_lock 안에서만)

        // ---- 로그 만들기 ----

        private static Part P(string text)
        {
            return new Part(text, TEXT);
        }

        private static Part Tag(string tag, ConsoleColor color)
        {
            return new Part(tag, color);
        }

        // 방 사람 번호 -> 나는 "나" 초록, 남은 "닉네임(맵 글자)" 빨강
        private static Part Who(int id)
        {
            if (id == _myId) return new Part("나", ME);

            lock (_lock)
            {
                string name = _names.TryGetValue(id, out string? n) ? n : $"#{id}";
                string mark = _marks.TryGetValue(id, out char m) ? $"({m})" : "";
                return new Part(name + mark, OTHER);
            }
        }

        // 닉네임만 아는 경우 (등수표, 랭킹, 접속 중) -> 나면 초록 + "<- 나", 남이면 빨강
        private static Part Nick(string nickname)
        {
            return nickname == _myNickname && nickname.Length > 0
                ? new Part(nickname + " <- 나", ME)
                : new Part(nickname, OTHER);
        }

        private static void Log(params Part[] parts)
        {
            lock (_lock)
            {
                _logs.Add(parts);
                if (_logs.Count > MAX_LOGS) _logs.RemoveAt(0);
            }

            _dirty = true;
        }

        private static void LogSent(string text)
        {
            Log(new Part($"[보냄] {text}", DIM));
        }

        // "[방] 1번 방 입장 : 나, 물고기3(1)"
        private static Part[] MemberLine(int roomId)
        {
            var parts = new List<Part> { Tag("[방]", INFO), P($" {roomId}번 방 입장 : ") };

            List<int> ids;
            lock (_lock)
            {
                ids = _names.Keys.ToList();
            }

            for (int i = 0; i < ids.Count; i++)
            {
                if (i > 0) parts.Add(P(", "));
                parts.Add(Who(ids[i]));
            }

            return parts.ToArray();
        }

        // "판번호,끝난시각,순위,인원,점수,킬,데스,아이템|..." -> 한 줄에 한 판씩
        private static void LogHistory(string games)
        {
            if (games.Length == 0)
            {
                Log(P("  (아직 끝까지 한 판이 없음)"));
                return;
            }

            foreach (string one in games.Split('|'))
            {
                string[] p = one.Split(',');
                if (p.Length < 8) continue;

                Log(P($"  #{p[0]} {p[1]} | {p[2]}등/{p[3]}명 | {p[4]}점 | 킬 {p[5]} 데스 {p[6]} | 아이템 {p[7]}"));
            }
        }

        // "1,물고기2,50|2,물고기1,50" -> 한 줄에 한 명씩
        private static void LogRanking(string top)
        {
            if (top.Length == 0)
            {
                Log(P("  (랭킹 비어 있음)"));
                return;
            }

            foreach (string one in top.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 3) continue;

                Log(P($"  {parts[0]}등 "), Nick(parts[1]), P($" {parts[2]}점"));
            }
        }

        // "물고기1,1|물고기2,0" -> 한 줄에 한 명씩 (방번호 0 = 대기실)
        private static void LogOnline(string users)
        {
            if (users.Length == 0)
            {
                Log(P("  (아무도 없음)"));
                return;
            }

            foreach (string one in users.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 2 || !int.TryParse(parts[1], out int roomId)) continue;

                string where = roomId > 0 ? $"게임 중 ({roomId}번 방)" : "대기실";
                Log(P("  "), Nick(parts[0]), P($"  {where}"));
            }
        }

        // "1,fish1,0|2,fish2,0" -> 한 줄에 한 명씩 "  1등 fish1 0점"
        private static void LogBoard(string board)
        {
            foreach (string one in board.Split('|'))
            {
                string[] parts = one.Split(',');
                if (parts.Length < 3) continue;

                Log(P($"  {parts[0]}등 "), Nick(parts[1]), P($" {parts[2]}점"));
            }
        }

        // ---- 그리기 ----

        // 그리기 작업 (화면에 쓰는 건 여기뿐). 바뀐 게 있을 때만, 없어도 REFRESH_MS마다 한 번
        private static async Task RenderLoopAsync()
        {
            DateTime lastDraw = DateTime.MinValue;

            while (!_quit)
            {
                await Task.Delay(RENDER_MS);

                bool due = (DateTime.UtcNow - lastDraw).TotalMilliseconds >= REFRESH_MS;
                if (!_dirty && !due) continue;

                try
                {
                    Draw();
                    lastDraw = DateTime.UtcNow;
                }
                catch (Exception ex) when (ex is IOException || ex is ArgumentOutOfRangeException)
                {
                    // 창 크기를 바꾸는 중이면 날 수 있음. 다음에 다시 그림
                    _lastWidth = 0;
                }
            }
        }

        private static void Draw()
        {
            lock (_screen)
            {
                if (_typing || _quit) return;
                _dirty = false;

                int width = Console.WindowWidth;
                int height = Console.WindowHeight;

                // 창 크기가 바뀌면 지우고 처음부터
                if (width != _lastWidth || height != _lastHeight)
                {
                    Console.Clear();
                    _lastWidth = width;
                    _lastHeight = height;
                }

                int logRow;
                if (height >= MIN_HEIGHT && width >= MIN_WIDTH)
                {
                    DrawMap();
                    DrawPlates(width);
                    WriteRow(HELP_ROW, width, new Part(HELP_TEXT, DIM));
                    WriteRow(HELP_ROW + 1, width, new Part("+" + new string('-', MAP_WIDTH) + "+  로그", DIM));
                    logRow = LOG_ROW;
                }
                else
                {
                    // 창이 작으면 맵은 숨기고 로그만
                    WriteRow(0, width, new Part($"창이 작아서 맵을 숨김 : 세로 {MIN_HEIGHT}줄, 가로 {MIN_WIDTH}칸 이상이면 보임 (지금 {height}줄 {width}칸)", ITEM));
                    WriteRow(1, width, new Part(HELP_TEXT, DIM));
                    logRow = 2;
                }

                // 로그 (입력 줄 = height - 2, 맨 아래 줄은 비워 둠 -> 엔터 쳐도 화면이 안 밀림)
                DrawLogs(logRow, height - 2, width);
                WriteRow(height - 2, width, P(""));

                Console.ResetColor();
            }
        }

        // 맵: 칸마다 글자, 색을 정하고 -> 줄마다 같은 색끼리 묶어서 씀
        private static void DrawMap()
        {
            var cells = new char[MAP_HEIGHT, MAP_WIDTH];
            var colors = new ConsoleColor[MAP_HEIGHT, MAP_WIDTH];

            for (int y = 0; y < MAP_HEIGHT; y++)
            {
                for (int x = 0; x < MAP_WIDTH; x++)
                {
                    cells[y, x] = ' ';
                    colors[y, x] = DIM;
                }
            }

            lock (_lock)
            {
                // 1. 덩치 범위 (반지름 안의 칸에 점). 서버 Player.CanReach와 같은 계산
                foreach (KeyValuePair<int, (int X, int Y, int Score)> kv in _players)
                {
                    int r = RadiusOf(kv.Value.Score);
                    ConsoleColor area = kv.Key == _myId ? ME_AREA : OTHER_AREA;

                    for (int dy = -r; dy <= r; dy++)
                    {
                        for (int dx = -r; dx <= r; dx++)
                        {
                            if (dx * dx + dy * dy <= r * r) Put(cells, colors, kv.Value.X + dx, kv.Value.Y + dy, '.', area);
                        }
                    }
                }

                // 2. 아이템
                foreach ((int X, int Y) item in _items)
                {
                    Put(cells, colors, item.X, item.Y, '*', ITEM);
                }

                // 3. 사람 (남 먼저, 나는 맨 위에)
                foreach (KeyValuePair<int, (int X, int Y, int Score)> kv in _players)
                {
                    if (kv.Key == _myId) continue;
                    char mark = _marks.TryGetValue(kv.Key, out char m) ? m : '?';
                    Put(cells, colors, kv.Value.X, kv.Value.Y, mark, OTHER);
                }

                if (_players.TryGetValue(_myId, out (int X, int Y, int Score) me))
                {
                    Put(cells, colors, me.X, me.Y, '@', ME);
                }
            }

            // 테두리
            string border = "+" + new string('-', MAP_WIDTH) + "+";
            WriteAt(0, 0, border, DIM);
            WriteAt(0, MAP_HEIGHT + 1, border, DIM);

            for (int y = 0; y < MAP_HEIGHT; y++)
            {
                Console.SetCursorPosition(0, y + 1);
                Console.ForegroundColor = DIM;
                Console.Write('|');

                // 같은 색끼리 묶어서 한 번에
                int x = 0;
                while (x < MAP_WIDTH)
                {
                    ConsoleColor color = colors[y, x];
                    var run = new StringBuilder();
                    while (x < MAP_WIDTH && colors[y, x] == color)
                    {
                        run.Append(cells[y, x]);
                        x++;
                    }

                    Console.ForegroundColor = color;
                    Console.Write(run.ToString());
                }

                Console.ForegroundColor = DIM;
                Console.Write('|');
            }

            // 방이 없으면 맵 가운데에 안내
            if (_myRoomId == 0)
            {
                WriteAt(3, MAP_HEIGHT / 2, "방 없음 : M 매칭, J 난입", DIM);
            }
        }

        // 이름표 2줄: 나 / 방의 다른 사람들
        private static void DrawPlates(int width)
        {
            var mine = new List<Part>();
            var others = new List<Part>();

            lock (_lock)
            {
                string myName = _myNickname.Length > 0 ? _myNickname : "닉네임 없음";
                mine.Add(new Part($"@ {myName}", ME));

                if (_myRoomId == 0)
                {
                    mine.Add(P(" | 대기실"));
                }
                else if (_players.TryGetValue(_myId, out (int X, int Y, int Score) me))
                {
                    mine.Add(P($" {me.Score}점 (반지름 {RadiusOf(me.Score)}) ({me.X},{me.Y})"));
                    if (IsSafe(_myId)) mine.Add(new Part(" 무적", INFO));
                    mine.Add(new Part(NearestItemText(me.X, me.Y), DIM));
                }
                else
                {
                    mine.Add(new Part(" 죽음 (부활 기다리는 중)", BAD));
                }

                // 방의 다른 사람 (번호 순)
                foreach (KeyValuePair<int, char> kv in _marks.OrderBy(kv => kv.Value))
                {
                    if (others.Count > 0) others.Add(P("   "));

                    string name = _names.TryGetValue(kv.Key, out string? n) ? n : $"#{kv.Key}";
                    others.Add(new Part($"{kv.Value} {name}", OTHER));

                    if (_players.TryGetValue(kv.Key, out (int X, int Y, int Score) p))
                    {
                        others.Add(P($" {p.Score}점 (반지름 {RadiusOf(p.Score)})"));
                        if (IsSafe(kv.Key)) others.Add(new Part(" 무적", INFO));
                    }
                    else if (_myRoomId != 0)
                    {
                        others.Add(new Part(" 죽음", DIM));
                    }
                }
            }

            WriteRow(PLATE_ROW, width, mine.ToArray());
            WriteRow(PLATE_ROW + 1, width, others.ToArray());
        }

        // 로그 마지막 몇 줄 (top부터 bottom 바로 위 줄까지)
        private static void DrawLogs(int top, int bottom, int width)
        {
            int count = Math.Max(0, bottom - top);

            List<Part[]> lines;
            lock (_lock)
            {
                lines = _logs.Skip(Math.Max(0, _logs.Count - count)).ToList();
            }

            for (int i = 0; i < count; i++)
            {
                Part[] line = i < lines.Count ? lines[i] : new[] { P("") };
                WriteRow(top + i, width, line);
            }
        }

        // 맵 칸 하나 정하기 (맵 밖이면 무시)
        private static void Put(char[,] cells, ConsoleColor[,] colors, int x, int y, char c, ConsoleColor color)
        {
            if (x < 0 || x >= MAP_WIDTH || y < 0 || y >= MAP_HEIGHT) return;

            cells[y, x] = c;
            colors[y, x] = color;
        }

        private static void WriteAt(int x, int y, string text, ConsoleColor color)
        {
            Console.SetCursorPosition(x, y);
            Console.ForegroundColor = color;
            Console.Write(text);
        }

        // 한 줄 쓰기: 조각마다 색 바꿔서 쓰고, 창 너비를 넘으면 자르고, 남는 칸은 공백으로 지움 (옛 글자 지우기)
        // 맨 오른쪽 칸은 안 씀 (쓰면 다음 줄로 넘어가면서 화면이 밀릴 수 있음)
        private static void WriteRow(int row, int width, params Part[] parts)
        {
            int max = width - 1;
            int used = 0;

            Console.SetCursorPosition(0, row);

            foreach (Part part in parts)
            {
                string text = Cut(part.Text, max - used);
                Console.ForegroundColor = part.Color;
                Console.Write(text);
                used += DisplayWidth(text);
            }

            if (used < max) Console.Write(new string(' ', max - used));
        }

        // ---- 입력 (그리기를 멈추고 맨 아래에서 받음) ----

        // 한 줄 입력. 입력 줄은 맨 아래에서 한 줄 위 -> 엔터를 쳐도 화면이 안 밀림
        private static string ReadInput(string prompt)
        {
            BeginInput(prompt);
            string text = Console.ReadLine() ?? "";
            EndInput();
            return text;
        }

        // 비번 입력: 글자 대신 * (스크린샷에 비번이 안 찍히게)
        private static string ReadPassword(string prompt)
        {
            BeginInput(prompt);

            var text = new StringBuilder();
            while (true)
            {
                ConsoleKeyInfo key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter) break;

                if (key.Key == ConsoleKey.Backspace)
                {
                    if (text.Length == 0) continue;
                    text.Length--;
                    Console.Write("\b \b");
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    text.Append(key.KeyChar);
                    Console.Write('*');
                }
            }

            EndInput();
            return text.ToString();
        }

        private static void BeginInput(string prompt)
        {
            lock (_screen)
            {
                _typing = true;

                int row = Math.Max(0, Console.WindowHeight - 2);
                WriteRow(row, Console.WindowWidth, new Part(prompt, HEAD));
                Console.SetCursorPosition(DisplayWidth(prompt), row);
                Console.ForegroundColor = HEAD;
                Console.CursorVisible = true;
            }
        }

        private static void EndInput()
        {
            lock (_screen)
            {
                Console.CursorVisible = false;
                Console.ResetColor();
                _typing = false;
            }

            _dirty = true;
        }

        // ---- 계산 ----

        // 덩치 (서버 Player.Radius와 같은 계산)
        private static int RadiusOf(int score)
        {
            return Math.Min(MAX_RADIUS, score / RADIUS_STEP);
        }

        // 부활 무적 중인가 (lock 안에서만 부름)
        private static bool IsSafe(int id)
        {
            return _safeUntil.TryGetValue(id, out DateTime until) && DateTime.UtcNow < until;
        }

        // 내 위치에서 가장 가까운 아이템 (가로 + 는 오른쪽, 세로 + 는 아래). lock 안에서만 부름
        private static string NearestItemText(int myX, int myY)
        {
            if (_items.Count == 0) return "";

            (int X, int Y) best = _items.OrderBy(i => Math.Abs(i.X - myX) + Math.Abs(i.Y - myY)).First();

            return $" | 가까운 아이템 가로 {best.X - myX} 세로 {best.Y - myY}";
        }

        // 화면에서 차지하는 칸 수 (한글은 2칸, 영어, 숫자, 기호는 1칸)
        private static int DisplayWidth(string text)
        {
            int width = 0;
            foreach (char c in text)
            {
                width += IsWide(c) ? 2 : 1;
            }

            return width;
        }

        // 칸 수에 맞게 자르기
        private static string Cut(string text, int maxWidth)
        {
            if (maxWidth <= 0) return "";

            int width = 0;
            for (int i = 0; i < text.Length; i++)
            {
                width += IsWide(text[i]) ? 2 : 1;
                if (width > maxWidth) return text.Substring(0, i);
            }

            return text;
        }

        // 한글이면 2칸 (영어, 한국어, 키보드 기호만 씀)
        private static bool IsWide(char c)
        {
            return (c >= 0xAC00 && c <= 0xD7A3)    // 한글 글자 (가 ~ 힣)
                || (c >= 0x3131 && c <= 0x318E);   // 낱자 (ㄱ ~ ㅣ)
        }
    }
}
