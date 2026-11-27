using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection.Metadata.Ecma335;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [9주차] 실시간 랭킹 — Redis Sorted Set
    ///
    ///  ── 키 하나에 전체 랭킹 ──
    ///
    ///    키      ba:rank:best          (게임:용도:종류 — 콜론으로 나누는 게 관례)
    ///    멤버    닉네임                 (이 게임은 닉네임 = 계정, 바뀌지 않음)
    ///    점수    최고 점수
    ///
    ///    Sorted Set 은 넣는 순간 점수 순으로 자리를 잡습니다.
    ///    그래서 TOP 10 도, "내가 몇 등인지" 도 바로 나옵니다.
    ///
    ///  ── 명령과 C# 메서드 ──
    ///
    ///    Redis 명령                              C#
    ///    ─────────────────────────────────────   ──────────────────────────────────────────
    ///    ZADD ba:rank:best 23 홍길동             SortedSetAddAsync(키, 닉, 점수)
    ///    ZREVRANGE ba:rank:best 0 9 WITHSCORES   SortedSetRangeByRankWithScoresAsync(키, 0, 9, Order.Descending)
    ///    ZREVRANK ba:rank:best 홍길동            SortedSetRankAsync(키, 닉, Order.Descending)
    ///    ZSCORE ba:rank:best 홍길동              SortedSetScoreAsync(키, 닉)
    ///    ZCARD ba:rank:best                      SortedSetLengthAsync(키)
    ///
    ///  ── 원본은 MySQL ──
    ///
    ///    Redis 를 껐다 켜서 비어 있으면 MySQL 의 players.best_score 로 다시 채웁니다(RebuildAsync).
    ///    그래서 Redis 에는 "잃어도 되는 것" 만 둡니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class RankingCache
    {
        public const string KEY = "ba:rank:best";

        public class Entry
        {
            public int    Rank     { get; set; }
            public string Nickname { get; set; } = "";
            public int    Score    { get; set; }
        }

        /// <summary>
        /// 최고 점수 갱신 — 판이 저장된 뒤 참가자마다 부릅니다
        ///
        /// 돌려주는 값 : 최고 기록이 바뀌었으면 true
        ///
        /// ★ 그냥 ZADD 를 하면 덮어씁니다
        ///   23점이던 사람이 이번 판 15점이면 15점이 됩니다. 그래서 "더 클 때만" 넣습니다.
        ///
        /// ★ 읽고 → 비교하고 → 쓰기 (세 단계)
        ///   ZSCORE 로 지금 점수를 읽고, C# 에서 비교하고, 클 때만 ZADD.
        ///   예제 R 3번에서 본 것처럼 세 단계 사이에 다른 요청이 끼어들 수 있는데,
        ///   우리 서버는 저장 작업자 "하나" 가 판을 차례로 처리하므로 끼어들 상대가 없습니다.
        ///   (서버가 여러 대가 되면 문제가 됩니다 → 최신 Redis 6.2+ 는 ZADD GT 한 명령으로 해결)
        /// </summary>
        public static async Task<bool> UpdateBestAsync(string nickname, int score)
        {
            // ═══════════════════════════════════════
            // TODO 2 : 최고 점수 갱신
            //
            //   Redis   ZSCORE ba:rank:best 닉네임          → 지금 점수 (없으면 nil)
            //           (더 크면) ZADD ba:rank:best 점수 닉네임
            //
            //   C#      double? now = await RedisCache.Db0.SortedSetScoreAsync(KEY, nickname);
            //           if (now == null || score > now.Value)
            //           {
            //               await RedisCache.Db0.SortedSetAddAsync(KEY, nickname, score);
            //               return true;
            //           }
            //           return false;
            //
            //   now == null : 랭킹에 처음 들어오는 사람 → 점수가 0 이어도 넣습니다
            // ═══════════════════════════════════════
            // [교수님 방식] IDatabase 를 한 번 받아 두고 재사용
            //   IDatabase db = RedisCache.Db0;
            //   double? now = await db.SortedSetScoreAsync(KEY, nickname);
            //   if (now == null || score > now.Value) { await db.SortedSetAddAsync(KEY, nickname, score); return true; }
            //   return false;


            // 1. 지금 점수 읽기 — ZSCORE ba:rank:best 닉네임
            double? now = await RedisCache.Db0.SortedSetScoreAsync(KEY, nickname);

            // 2. 더 클 때만 넣기 — ZADD ba:rank:best 점수 닉네임
            //    now == null : 랭킹에 처음 들어오는 사람 → 0점이어도 넣습니다
            if (now == null || score > now.Value)
            {
                await RedisCache.Db0.SortedSetAddAsync(KEY, nickname, score);
                return true;
            }

            // 3. 기존 최고 점수가 더 높음 → 그대로
            return false;
        }

        /// <summary>TOP N — 점수 높은 순</summary>
        public static async Task<List<Entry>> TopAsync(int n)
        {
            // ═══════════════════════════════════════
            // TODO 3 : TOP N
            //
            //   Redis   ZREVRANGE ba:rank:best 0 (n-1) WITHSCORES
            //   C#      SortedSetRangeByRankWithScoresAsync(KEY, 0, n - 1, Order.Descending)
            //
            //   돌려받는 것 : SortedSetEntry[]   — e.Element (멤버, RedisValue) · e.Score (double)
            //   8주차 RankingRepository.TopAsync 처럼 List 로 옮겨 담습니다.
            //     Nickname = e.Element.ToString()
            //     Score    = (int)e.Score
            //     Rank     = i + 1        ← 배열 순서가 곧 순위
            // ═══════════════════════════════════════
            SortedSetEntry[] rows = await RedisCache.Db0.SortedSetRangeByRankWithScoresAsync(
                KEY, 0, n - 1, Order.Descending);

            var list = new List<Entry>();
            for(int i = 0; i < rows.Length; i++)
            {
                list.Add(new Entry
                {
                    Rank = i + 1,
                    Nickname = rows[i].Element.ToString(),
                    Score = (int)rows[i].Score,
                });
            }
            // [내 코드] IDatabase 를 받아 두고 쓰기 — Redis 를 한 번만 부르니 교수님은 바로 씀
            //IDatabase db = RedisCache.Db0;

            // 1. 점수 높은 순으로 0 ~ n-1 번째-ZREVRANGE ba:rank:best 0 (n-1) WITHSCORES
            //SortedSetEntry[] top = await db.SortedSetRangeByRankWithScoresAsync(
            //    KEY, 0, n - 1, Order.Descending);

            // 2. 배열 → List — 배열 순서가 곧 순위
            //var list = new List<Entry>();
            //for (int i = 0; i < top.Length; i++)
            //{
            //list.Add(new Entry
            //{
            //Rank = i + 1,
            //Nickname = top[i].Element.ToString(),
            //Score = (int)top[i].Score,
            //});
            //}

            return list;
        }

        /// <summary>
        /// 내 순위 (1위부터). 랭킹에 없으면 null
        ///
        /// ★ ZREVRANK 는 0부터 셉니다. 1등이 0 입니다. 그래서 + 1.
        /// ★ 없는 멤버면 Redis 가 nil 을 주고, C# 에서는 null 이 옵니다. (8주차 NULL 과 같은 이야기)
        /// </summary>
        public static async Task<int?> RankOfAsync(string nickname)
        {
            // ═══════════════════════════════════════
            // TODO 4 : 내 순위
            //
            //   Redis   ZREVRANK ba:rank:best 닉네임
            //   C#      long? r = await SortedSetRankAsync(KEY, nickname, Order.Descending);
            //
            //   r 이 null 이면 null, 아니면 (int)r + 1
            // ═══════════════════════════════════════
            //[교수님 코드]
            //long? r = await RedisCache.Db0.SortedSetRankAsync(KEY, nickname, Order.Descending);
            //return r == null? null : (int)r.Value + 1;

            //[내 코드]
            // 1. 내 순위 (0부터)-ZREVRANK ba:rank:best 닉네임
            long? r = await RedisCache.Db0.SortedSetRankAsync(KEY, nickname, Order.Descending);

            // 2. 랭킹에 없으면 null, 있으면 1위부터로
            if (r == null)
                return null;

            return (int)r.Value + 1;
        }

        /// <summary>랭킹에 몇 명 있나</summary>
        public static async Task<long> CountAsync()
            => await RedisCache.Db0.SortedSetLengthAsync(KEY);

        /// <summary>
        /// MySQL 에서 다시 채우기 — Redis 가 비어 있을 때 (처음 켰을 때, 재시작했을 때)
        ///
        /// 돌려주는 값 : 채운 사람 수
        /// </summary>
        public static async Task<int> RebuildAsync()
        {
            // ── MySQL 에서 읽기 (8주차와 같은 모양, 완성본) ──
            List<RankingRepository.ScoreRow> rows = await RankingRepository.AllBestScoresAsync();

            // ═══════════════════════════════════════
            // TODO 5 : Redis 다시 채우기
            //
            //   1. 키를 지운다                    KeyDeleteAsync(KEY)
            //   2. 1000명씩 묶어서 넣는다         SortedSetAddAsync(KEY, SortedSetEntry[])
            //        new SortedSetEntry(닉네임, 점수)
            //
            //   ★ 한 명씩 10만 번 보내면 왕복이 10만 번입니다.
            //     묶어서 보내면 ZADD 한 번에 1000명 — 왕복이 100번으로 줄어듭니다.
            // ═══════════════════════════════════════

            //[내 코드]
            const int BATCH = 1000; // 한 번에 보낼 사람 수
            IDatabase db = RedisCache.Db0; // Redis를 여러 번 부르니 한 번 받아 둠

            // 1. 키 지우기-DEL ba:rank:best
            await db.KeyDeleteAsync(KEY);

            // 2. 1000명씩 묶어서 넣기-ZADD ba:rank:best 점수 닉 점수 닉 ...
            var batch = new List<SortedSetEntry>(BATCH);
            foreach (RankingRepository.ScoreRow row in rows)
            {
                batch.Add(new SortedSetEntry(row.Nickname, row.BestScore));

                if (batch.Count == BATCH)
                {
                    await db.SortedSetAddAsync(KEY, batch.ToArray());
                    batch.Clear();
                }
            }

            // 3. 1000명이 안 되는 나머지
            if (batch.Count > 0)
                await db.SortedSetAddAsync(KEY, batch.ToArray());

            return rows.Count;

            //[교수님 코드]
            //IDatabase db = RedisCache.Db0;
            //await db.KeyDeleteAsync(KEY);

            //var batch = new List<SortedSetEntry>(1000);
            //foreach (var row in rows)
            //{
                //batch.Add(new SortedSetEntry(row.Nickname, row.BestScore));
                //if(batch.Count >= 1000)
                    //{
                        //await db.SortedSetAddAsync(KEY, batch.ToArray());
                        //batch.Clear();
                    //}
                //}
            //if (batch.Count > 0)
                //await db.SortedSetAddAsync(KEY, batch.ToArray());

            //return rows.Count;
        }

        /// <summary>
        /// 서버 시작 · 재연결 때 — 비어 있으면 다시 채웁니다 (완성본)
        /// </summary>
        public static async Task EnsureFilledAsync(string why)
        {
            if (!RedisCache.IsAvailable || !Db.IsAvailable) return;

            try
            {
                if (await RedisCache.Db0.KeyExistsAsync(KEY))
                {
                    Console.WriteLine($"[랭킹] Redis 에 {await CountAsync()}명 있음 ({why})");
                    return;
                }

                var sw = Stopwatch.StartNew();
                int n = await RebuildAsync();
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[랭킹] Redis 가 비어 있어 MySQL 에서 {n}명을 채웠습니다 ({sw.ElapsedMilliseconds}ms · {why})");
                Console.ResetColor();
            }
            catch (NotImplementedException ex)
            {
                Console.WriteLine($"[랭킹] {ex.Message} 가 비어 있습니다 — Redis 를 채우지 않았습니다.");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[랭킹] 다시 채우기 실패 : {ex.Message}");
            }
        }
    }
}
