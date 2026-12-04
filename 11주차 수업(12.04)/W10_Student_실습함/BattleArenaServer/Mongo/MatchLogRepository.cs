using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MongoDB.Driver;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [10주차] 판 로그 저장 · 조회
    ///
    ///  ── SQL 과 MongoDB ──
    ///
    ///    SQL                                         MongoDB (C#)
    ///    ─────────────────────────────────────────   ──────────────────────────────────────────────
    ///    INSERT INTO … VALUES (…)                    Logs.InsertOneAsync(문서)
    ///    SELECT … WHERE match_id = 7                 Logs.Find(x => x.MatchId == 7).FirstOrDefaultAsync()
    ///    … WHERE 홍길동이 참가한 판                   Filter.Eq("players.nickname", "홍길동")   ← 배열 안을 바로 찾음
    ///      ORDER BY ended_at DESC LIMIT 5              .SortByDescending(x => x.EndedAt).Limit(5)
    ///
    ///  ★ 필터는 Builders(또는 람다)로 만든다 — 문자열로 조립하지 않는다 (8주차 인젝션과 같은 원칙)
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class MatchLogRepository
    {
        /// <summary>판 로그 하나 넣기</summary>
        public static async Task InsertAsync(MatchLog log)
        {
            // ═══════════════════════════════════════
            // TODO 2 : 판 로그 넣기
            //
            //   SQL     INSERT INTO match_logs …
            //   C#      await MongoStore.Logs.InsertOneAsync(log);
            //
            //   ★ 넣고 나면 log.Id 에 MongoDB 가 만든 ObjectId 가 채워집니다 (MySQL 의 LastInsertedId 자리)
            //   ★ 같은 match_id 를 또 넣으면 MongoWriteException (DuplicateKey · 11000) — 8주차 1062 와 같음
            // ═══════════════════════════════════════
            
            //[내 코드]
            // 1. 컬렉션 가져옴
            IMongoCollection<MatchLog> logs = MongoStore.Logs;

            // 2. 문서 하나 넣기
            await logs.InsertOneAsync(log);


            //[교수님 코드]
            //await MongoStore.Logs.InsertOneAsync(log);
        }

        /// <summary>이 닉네임이 참가한 최근 판 n개 (최신부터)</summary>
        public static async Task<List<MatchLog>> RecentByNicknameAsync(string nickname, int n)
        {
            // ═══════════════════════════════════════
            // TODO 3 : 최근 판 n개
            //
            //   SQL     SELECT … FROM match_results JOIN matches …
            //           WHERE nickname = @nick ORDER BY ended_at DESC LIMIT @n     ← 테이블 두 개를 이어야 함
            //   Mongo   { "players.nickname": "홍길동" } 정렬 { ended_at: -1 } 제한 5   ← 문서 하나에 다 있음
            //
            //   C#      var filter = Builders<MatchLog>.Filter.Eq("players.nickname", nickname);
            //           return await MongoStore.Logs.Find(filter)
            //                                       .SortByDescending(x => x.EndedAt)
            //                                       .Limit(n)
            //                                       .ToListAsync();
            //
            //   ★ "players.nickname" — 점(.)으로 배열 안의 칸을 가리킵니다.
            //     배열 원소 중 하나라도 맞으면 그 문서가 나옵니다.
            // ═══════════════════════════════════════

            //[내 코드]//[교수님 코드] 따라씀..
            // 1. 필터 : players 배열 안에 이 닉네임이 있는 판
            var filter = Builders<MatchLog>.Filter.Eq("players.nickname", nickname);

            // 2. 찾기 -> 최신순 -> n개만 -> List로
            return await MongoStore.Logs.Find(filter)
                                        .SortByDescending(x => x.EndedAt)
                                        .Limit(n)
                                        .ToListAsync();

        }

        /// <summary>MySQL 판 번호로 판 로그 찾기 (없으면 null)</summary>
        public static async Task<MatchLog?> FindByMatchIdAsync(long matchId)
        {
            // ═══════════════════════════════════════
            // TODO 4 : 판 번호로 찾기
            //
            //   SQL     SELECT … WHERE match_id = @id
            //   C#      return await MongoStore.Logs.Find(x => x.MatchId == matchId).FirstOrDefaultAsync();
            //
            //   ★ 람다(x => …)로 써도 드라이버가 { match_id: 7 } 필터로 바꿔 줍니다.
            //   ★ 없으면 null — 8주차 ReadAsync() == false, 9주차 Redis nil 과 같은 이야기
            // ═══════════════════════════════════════
            //[내 코드][교수님 코드] 따라씀...
            // 판 번호가 같은 문서 하나 (없으면 null)
            return await MongoStore.Logs.Find(x => x.MatchId == matchId).FirstOrDefaultAsync();
        }

        /// <summary>판 로그 개수 (완성본)</summary>
        public static async Task<long> CountAsync()
            => await MongoStore.Logs.CountDocumentsAsync(FilterDefinition<MatchLog>.Empty);
    }
}
