using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MongoDB.Driver;
using MySqlConnector;
using StackExchange.Redis;

namespace FishGame.Server
{
    // 서버 창 명령
    //   log 닉네임     그 사람이 나온 최근 판 5개 (MongoDB)
    //   replay 판번호  그 판에서 일어난 일 (MongoDB)
    //   rank           랭킹 TOP 10 (Redis와 MySQL 둘 다, 걸린 시간 비교)
    //   rebuild        Redis 랭킹을 MySQL에서 다시 채우기
    //   who            접속 중 목록 (Redis와 메모리 둘 다, 같은지 비교)
    //   locks          로그인 잠금 (Redis 키 값, 남은 시간)
    //   stats          통계 지금 찍기 (30초마다 저절로도 찍힘)
    //   quit           안전한 종료 (판 끝내고 저장하고 접속 정리)
    // 입력 기다리기(ReadLine)는 Task.Run으로 따로 -> 접속 받기, 틱을 안 막음
    public static class ServerConsole
    {
        private const int LOG_COUNT = 5;
        private const int RANK_COUNT = 10;

        public static async Task RunAsync()
        {
            while (true)
            {
                string? line = await Task.Run(Console.ReadLine);
                if (line == null) return;   // 입력을 못 받는 환경

                string cmd = line.Trim();

                if (cmd.StartsWith("log "))
                {
                    await PrintLogsAsync(cmd.Substring(4).Trim());
                }
                else if (cmd.StartsWith("replay "))
                {
                    if (int.TryParse(cmd.Substring(7).Trim(), out int gid)) await PrintReplayAsync(gid);
                    else Console.WriteLine("  사용법 : replay 판번호 (예 : replay 3)");
                }
                else if (cmd == "rank")
                {
                    await PrintRankAsync();
                }
                else if (cmd == "rebuild")
                {
                    if (RedisStore.IsAvailable) await RankingCache.SyncAsync("rebuild 명령");
                    else Console.WriteLine("  Redis 연결 안 됨");
                }
                else if (cmd == "who")
                {
                    await PrintWhoAsync();
                }
                else if (cmd == "locks")
                {
                    await LoginLock.PrintAsync();
                }
                else if (cmd == "stats")
                {
                    ServerStats.Print();
                }
                else if (cmd == "quit")
                {
                    await GameServer.Instance.ShutdownAsync();
                    return;
                }
                else if (cmd.Length > 0)
                {
                    Console.WriteLine("  명령 : log 닉네임 (최근 판) / replay 판번호 (판 다시 보기) / rank (랭킹) / rebuild (랭킹 다시 채우기) / who (접속 중) / locks (로그인 잠금) / stats (통계) / quit (안전한 종료)");
                }
            }
        }

        // log 닉네임 : 최근 판 목록 (걸린 시간도 찍음 -> 인덱스 덕분에 빠른지 확인)
        private static async Task PrintLogsAsync(string nickname)
        {
            if (!MongoStore.IsAvailable)
            {
                Console.WriteLine("  MongoDB 설정이 없음");
                return;
            }

            try
            {
                var sw = Stopwatch.StartNew();
                List<FishLog> logs = await FishLogRepository.RecentByNicknameAsync(nickname, LOG_COUNT);
                sw.Stop();

                Console.WriteLine($"  -- {nickname}의 최근 판 {logs.Count}개 (MongoDB, {sw.Elapsed.TotalMilliseconds:0.0}ms) --");
                if (logs.Count == 0)
                {
                    Console.WriteLine("  판 기록 없음");
                    return;
                }

                foreach (FishLog log in logs)
                {
                    LogPlayer? me = log.Players.Find(p => p.Nickname == nickname);
                    if (me == null) continue;

                    Console.WriteLine($"  gid {log.Gid} | {log.EndedAt.ToLocalTime():MM-dd HH:mm} | {me.Ranking}등/{log.Players.Count}명 | " +
                        $"{me.Score}점 | 킬 {me.Kills} 데스 {me.Deaths} | 사건 {log.Events.Count}개");
                }
            }
            catch (Exception ex) when (ex is TimeoutException || ex is MongoException)
            {
                Console.WriteLine($"  MongoDB에서 못 읽음 ({ex.GetType().Name}) : 게임은 그대로");
            }
        }

        // replay 판번호 : 그 판의 사건을 시간 순서대로
        private static async Task PrintReplayAsync(int gid)
        {
            if (!MongoStore.IsAvailable)
            {
                Console.WriteLine("  MongoDB 설정이 없음");
                return;
            }

            try
            {
                FishLog? log = await FishLogRepository.FindByGidAsync(gid);
                if (log == null)
                {
                    Console.WriteLine($"  gid {gid} 판 로그 없음");
                    return;
                }

                Console.WriteLine($"  -- gid {log.Gid} 판 ({log.RoomId}번 방, {log.EndReason}) " +
                    $"{log.StartedAt.ToLocalTime():HH:mm:ss} ~ {log.EndedAt.ToLocalTime():HH:mm:ss} --");

                foreach (LogEvent e in log.Events)
                {
                    Console.WriteLine($"  {e.T,6:0.0}초  {EventText(e)}");
                }

                Console.WriteLine("  결과 : " + string.Join(", ", log.Players.Select(p => $"{p.Ranking}등 {p.Nickname} {p.Score}점")));
            }
            catch (Exception ex) when (ex is TimeoutException || ex is MongoException)
            {
                Console.WriteLine($"  MongoDB에서 못 읽음 ({ex.GetType().Name}) : 게임은 그대로");
            }
        }

        // rank : 같은 랭킹을 Redis와 MySQL에서 각각 읽어서 결과와 걸린 시간 비교
        private static async Task PrintRankAsync()
        {
            // 1. Redis
            if (RedisStore.IsAvailable)
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    List<RankRow> top = await RankingCache.TopAsync(RANK_COUNT);
                    long total = await RankingCache.CountAsync();
                    sw.Stop();

                    Console.WriteLine($"  -- 랭킹 TOP {RANK_COUNT} (Redis, {sw.Elapsed.TotalMilliseconds:0.0}ms, 전체 {total}명) --");
                    PrintRows(top);
                }
                catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
                {
                    Console.WriteLine($"  Redis에서 못 읽음 ({ex.GetType().Name})");
                }
            }
            else
            {
                Console.WriteLine("  Redis 연결 안 됨");
            }

            // 2. MySQL (원본)
            try
            {
                var sw = Stopwatch.StartNew();
                List<RankRow> top = await RankingRepository.TopAsync(RANK_COUNT);
                sw.Stop();

                Console.WriteLine($"  -- 같은 랭킹을 MySQL에서 ({sw.Elapsed.TotalMilliseconds:0.0}ms) --");
                PrintRows(top);
            }
            catch (MySqlException ex)
            {
                Console.WriteLine($"  MySQL에서 못 읽음 ({ex.Number})");
            }
        }

        // who : 접속 중 목록을 Redis(사본)와 메모리(원본)에서 각각 -> 같은지 비교
        private static async Task PrintWhoAsync()
        {
            // 1. Redis
            if (RedisStore.IsAvailable)
            {
                try
                {
                    List<PresenceCache.Entry> redis = await PresenceCache.ListAsync();
                    Console.WriteLine($"  -- 접속 중 {redis.Count}명 (Redis) --");
                    PrintEntries(redis);
                }
                catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
                {
                    Console.WriteLine($"  Redis에서 못 읽음 ({ex.GetType().Name})");
                }
            }
            else
            {
                Console.WriteLine("  Redis 연결 안 됨");
            }

            // 2. 메모리 (원본)
            List<PresenceCache.Entry> memory = GameServer.Instance.OnlineList();
            Console.WriteLine($"  -- 접속 중 {memory.Count}명 (메모리) --");
            PrintEntries(memory);
        }

        private static void PrintEntries(List<PresenceCache.Entry> list)
        {
            if (list.Count == 0)
            {
                Console.WriteLine("  아무도 없음");
                return;
            }

            foreach (PresenceCache.Entry e in list)
            {
                string where = e.RoomId > 0 ? $"{e.RoomId}번 방" : "대기실";
                Console.WriteLine($"  {e.Nickname}  {where}");
            }
        }

        private static void PrintRows(List<RankRow> rows)
        {
            if (rows.Count == 0)
            {
                Console.WriteLine("  랭킹 비어 있음");
                return;
            }

            foreach (RankRow r in rows)
            {
                Console.WriteLine($"  {r.Rank,3}등  {r.Nickname}  {r.Score}점");
            }
        }

        // 사건 하나 -> 한 줄 (종류마다 쓰는 칸이 다름)
        private static string EventText(LogEvent e)
        {
            return e.Type switch
            {
                "item" => $"{e.Who} 아이템 ({e.X},{e.Y}) -> {e.Score}점",
                "lead" => $"{e.Who} 1등! ({e.Score}점)",
                "kill" => $"{e.Who} -> {e.Target} 잡아먹음 (덮음 {e.Cover * 100:0}%) -> {e.Score}점",
                "respawn" => $"{e.Who} 부활 ({e.X},{e.Y})",
                "join" => $"{e.Who} 난입 ({e.X},{e.Y})",
                "leave" => $"{e.Who} 나감",
                _ => $"{e.Type} {e.Who}",
            };
        }
    }
}