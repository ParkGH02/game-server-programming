using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FishGame.LoadTest
{
    // 부하 테스트 : 봇 N명을 한꺼번에 붙여서 서버가 버티는지 봄
    // 실행 : 봇 수를 물어봄 (실행 인자로 줘도 됨 FishGame.LoadTest.exe 50)
    // 봇 쪽에서 재는 것 : 로그인, 랭킹 응답 시간 / 판 동안 받은 STATE 수 / 실패
    // 서버 쪽은 서버 창 [통계] 줄 (틱 평균, 최대, 끊음)로 봄
    // 결과는 화면 + 실행 폴더의 부하테스트_결과.txt에 이어서 씀 (보고서용)
    internal class Program
    {
        private const int DEFAULT_BOTS = 10;
        private const int MAX_BOTS = 300;           // 아이디 bot_001 ~ bot_300
        private const int PROGRESS_SECONDS = 5;     // 진행 상황 찍는 간격
        private const double TICKS_PER_SECOND = 1000.0 / 33;   // 서버 틱 33ms -> STATE 초당 약 30번
        private const string RESULT_FILE = "부하테스트_결과.txt";

        // 진행 상황 (봇들이 동시에 더함 -> Interlocked)
        private static int _loggedIn;
        private static int _inRoom;
        private static int _gameEnd;

        public static void AddLoggedIn() => Interlocked.Increment(ref _loggedIn);
        public static void AddInRoom() => Interlocked.Increment(ref _inRoom);
        public static void AddGameEnd() => Interlocked.Increment(ref _gameEnd);

        static async Task Main(string[] args)
        {
            Console.WriteLine("=== FishGame 부하 테스트 ===");
            Console.WriteLine("서버를 먼저 켜 두세요. 판이 짧으면 빨리 끝남 (서버 --round 60)");

            int count = ReadBotCount(args);
            var bots = Enumerable.Range(1, count).Select(n => new Bot(n)).ToList();

            Console.WriteLine($"[시작] 봇 {count}명 한꺼번에 접속 ({bots[0].LoginId} ~ {bots[^1].LoginId})");
            var total = Stopwatch.StartNew();

            // 봇 전부 동시에 + 진행 상황
            Task all = Task.WhenAll(bots.Select(b => b.RunAsync()));
            while (await Task.WhenAny(all, Task.Delay(PROGRESS_SECONDS * 1000)) != all)
            {
                Console.WriteLine($"[진행] {total.Elapsed.TotalSeconds:0}초 | 로그인 {_loggedIn}/{count} | " +
                                  $"방에 들어감 {_inRoom} | 판 끝 {_gameEnd}");
            }

            string report = MakeReport(bots.Select(b => b.Result).ToList(), count, total.Elapsed.TotalSeconds);
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine(report);
            Console.ResetColor();

            // 실패한 봇은 이유별로 몇 명인지
            foreach (var g in bots.Where(b => b.Result.Error != null).GroupBy(b => b.Result.Error))
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[실패] {g.Key} : {g.Count()}명 (예 {g.First().LoginId})");
                Console.ResetColor();
            }

            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, RESULT_FILE), report + Environment.NewLine, Encoding.UTF8);
            Console.WriteLine($"[저장] {RESULT_FILE}에 이어서 씀");
            Console.WriteLine("아무 키나 누르면 끝");
            Console.ReadKey(true);
        }

        private static int ReadBotCount(string[] args)
        {
            if (args.Length > 0 && int.TryParse(args[0], out int fromArg)) return Math.Clamp(fromArg, 1, MAX_BOTS);

            Console.Write($"봇 몇 명? (Enter = {DEFAULT_BOTS}) : ");
            string? line = Console.ReadLine();
            return int.TryParse(line, out int n) ? Math.Clamp(n, 1, MAX_BOTS) : DEFAULT_BOTS;
        }

        // 결과 표 (화면, 파일 같이 씀)
        private static string MakeReport(List<BotResult> results, int count, double seconds)
        {
            List<double> login = results.Where(r => r.LoggedIn).Select(r => r.LoginMs).ToList();
            List<double> rank = results.SelectMany(r => r.RankMs).ToList();
            List<string> sources = results.SelectMany(r => r.RankSources).ToList();
            List<BotResult> played = results.Where(r => r.GotGameEnd && r.RoomSeconds > 0).ToList();
            double statePerSec = played.Count > 0 ? played.Average(r => r.StateCount / r.RoomSeconds) : 0;

            string sourceText = string.Join(" / ", sources.GroupBy(s => s).Select(g => $"{g.Key} {g.Count()}"));

            var sb = new StringBuilder();
            sb.AppendLine($"=== 결과 : 봇 {count}명 ({DateTime.Now:MM-dd HH:mm}, {seconds:0}초 걸림) ===");
            sb.AppendLine($"로그인  성공 {login.Count}/{count} | {Stats(login)}");
            sb.AppendLine($"랭킹    {rank.Count}번 | {Stats(rank)} | {sourceText}");
            sb.AppendLine($"STATE   봇마다 초당 평균 {statePerSec:0.0}번 (서버 틱대로면 약 {TICKS_PER_SECOND:0}번)");
            sb.Append($"판 끝   {played.Count}/{count} | 실패 {results.Count(r => r.Error != null)}명");
            return sb.ToString();
        }

        // 평균, 95% 지점(100명 중 95번째로 빠른 값), 최대
        private static string Stats(List<double> ms)
        {
            if (ms.Count == 0) return "값 없음";

            List<double> sorted = ms.OrderBy(x => x).ToList();
            double p95 = sorted[(int)Math.Ceiling(sorted.Count * 0.95) - 1];
            return $"평균 {ms.Average():0.0}ms | 95% {p95:0.0}ms | 최대 {sorted[^1]:0.0}ms";
        }
    }
}
