using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MySqlConnector;
using StackExchange.Redis;

namespace FishGame.Server
{
    // 전체 랭킹 (Redis Sorted Set)
    //   키 fish:rank:best / 멤버 닉네임 (한 번 정하면 안 바뀜) / 점수 최고 점수
    //   넣는 순간 점수 순으로 자리를 잡아서 TOP 10, 내 순위가 바로 나옴
    //
    //   Redis 명령                       C#
    //   ZSCORE 키 닉네임                 SortedSetScoreAsync
    //   ZADD 키 점수 닉네임              SortedSetAddAsync
    //   ZREVRANGE 키 0 9 WITHSCORES      SortedSetRangeByRankWithScoresAsync(..., Order.Descending)
    //   ZREVRANK 키 닉네임               SortedSetRankAsync(..., Order.Descending)
    //   ZCARD 키                         SortedSetLengthAsync
    public static class RankingCache
    {
        public const string KEY = "fish:rank:best";
        private const int BATCH = 1000;   // 다시 채울 때 한 번에 보낼 사람 수

        // 최고 점수 갱신 (판 저장 뒤 참가자마다). 바뀌었으면 true
        // 그냥 ZADD는 덮어씀 (50점이던 사람이 이번 판 20점이면 20점이 됨) -> 더 클 때만
        // 읽기 -> 비교 -> 쓰기 사이에 다른 요청이 끼어들 수 있지만, 저장 작업자가 하나라 차례로만 불림
        public static async Task<bool> UpdateBestAsync(string nickname, int score)
        {
            IDatabase db = RedisStore.Db0;   // 두 번 부르니 받아 둠

            // 1. 지금 점수 (랭킹에 처음이면 null)
            double? now = await db.SortedSetScoreAsync(KEY, nickname);

            // 2. 더 클 때만 넣기 (처음이면 0점이어도 넣음)
            if (now != null && score <= now.Value) return false;

            await db.SortedSetAddAsync(KEY, nickname, score);
            return true;
        }

        // TOP count (점수 높은 순)
        public static async Task<List<RankRow>> TopAsync(int count)
        {
            SortedSetEntry[] rows = await RedisStore.Db0.SortedSetRangeByRankWithScoresAsync(
                KEY, 0, count - 1, Order.Descending);

            var list = new List<RankRow>();
            for (int i = 0; i < rows.Length; i++)
            {
                list.Add(new RankRow
                {
                    Rank = i + 1,   // 배열 순서가 곧 순위
                    Nickname = rows[i].Element.ToString(),
                    Score = (int)rows[i].Score,
                });
            }

            return list;
        }

        // 내 순위와 점수 (랭킹에 없으면 null)
        // ZREVRANK는 0부터 세서 +1
        public static async Task<RankRow?> FindMeAsync(string nickname)
        {
            IDatabase db = RedisStore.Db0;   // 두 번 부르니 받아 둠

            long? r = await db.SortedSetRankAsync(KEY, nickname, Order.Descending);
            if (r == null) return null;

            double? score = await db.SortedSetScoreAsync(KEY, nickname);

            return new RankRow { Rank = (int)r.Value + 1, Nickname = nickname, Score = (int)(score ?? 0) };
        }

        // 랭킹에 몇 명
        public static async Task<long> CountAsync()
        {
            return await RedisStore.Db0.SortedSetLengthAsync(KEY);
        }

        // MySQL 원본으로 다시 채우기 -> 채운 사람 수
        // 한 명씩 보내면 사람 수만큼 왕복 -> 1000명씩 묶어서 ZADD 한 번
        public static async Task<int> RebuildAsync()
        {
            List<RankRow> rows = await RankingRepository.AllAsync();
            IDatabase db = RedisStore.Db0;

            // 1. 지우기 (DEL fish:rank:best)
            await db.KeyDeleteAsync(KEY);

            // 2. 1000명씩 넣기 (ZADD 키 점수 닉 점수 닉 ...)
            var batch = new List<SortedSetEntry>(BATCH);
            foreach (RankRow row in rows)
            {
                batch.Add(new SortedSetEntry(row.Nickname, row.Score));

                if (batch.Count == BATCH)
                {
                    await db.SortedSetAddAsync(KEY, batch.ToArray());
                    batch.Clear();
                }
            }

            // 3. 1000명이 안 되는 나머지
            if (batch.Count > 0) await db.SortedSetAddAsync(KEY, batch.ToArray());

            return rows.Count;
        }

        // 서버 시작, Redis 다시 연결 때: MySQL 원본으로 덮어쓰기
        // 비어 있을 때만 채우면 끊긴 동안 끝난 판이 빠진 채로 남음 -> 항상 덮어씀
        // 실패해도 게임은 그대로 (여기서 다 잡음)
        public static async Task SyncAsync(string why)
        {
            if (!RedisStore.IsAvailable || !Db.IsAvailable) return;

            try
            {
                var sw = Stopwatch.StartNew();
                int count = await RebuildAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[랭킹] MySQL -> Redis {count}명 채움 ({sw.ElapsedMilliseconds}ms, {why})");
                Console.ResetColor();
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException || ex is MySqlException)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[랭킹] 다시 채우기 실패 ({ex.GetType().Name}) : 게임은 그대로");
                Console.ResetColor();
            }
        }
    }
}