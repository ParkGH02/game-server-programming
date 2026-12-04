using System;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [10주차] MongoDB 연결 담당
    ///
    ///  ── MySQL · Redis 와 비교 ──
    ///
    ///              MySQL                 Redis                     MongoDB
    ///    ───────   ───────────────────   ───────────────────────   ─────────────────────────
    ///    연결      함수마다 열고 닫기     ConnectionMultiplexer 하나   MongoClient 하나 (안에 풀)
    ///    이름      데이터베이스 · 테이블   키                          데이터베이스 · 컬렉션
    ///    한 건     한 줄 (칸이 정해짐)     값 하나 · 자료구조           문서 하나 (JSON, 모양 자유)
    ///
    ///  ★ MongoClient 도 Redis 처럼 하나를 끝까지 같이 씁니다.
    ///    안에 커넥션 풀이 있어서 여러 쓰레드가 같이 써도 됩니다. (공식 문서 권장)
    ///
    ///  ★ MongoDB 가 없어도 서버는 뜹니다. 판 로그만 남지 않습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class MongoStore
    {
        public const string DB_NAME   = "battlearena";
        public const string LOGS_NAME = "match_logs";

#pragma warning disable CS0649   // TODO 1 을 채우면 _db 에 값이 들어갑니다
        private static IMongoDatabase? _db;
#pragma warning restore CS0649

        public static bool IsAvailable => _db != null;

        /// <summary>판 로그 컬렉션 (MySQL 의 테이블 자리)</summary>
        public static IMongoCollection<MatchLog> Logs => _db!.GetCollection<MatchLog>(LOGS_NAME);

        public static async Task<bool> ConnectAsync()
        {
            string config = Db.MongoConfig;
            if (config.Length == 0)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[Mongo] dbsettings.json 에 \"Mongo\" 항목이 없습니다. MongoDB 없이 시작합니다.");
                Console.ResetColor();
                return false;
            }

            try
            {
                // ═══════════════════════════════════════
                // TODO 1 : MongoDB 연결 확인
                //
                //   1. var client = new MongoClient(config);     ← 아직 연결 안 함 (처음 명령 때 붙음)
                //   2. IMongoDatabase db = client.GetDatabase(DB_NAME);
                //   3. ping 명령으로 진짜 붙는지 확인
                //        await db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
                //      MySQL 의 SELECT VERSION() · Redis 의 PING 과 같은 역할
                //   4. "[Mongo] 연결 성공 — battlearena" 출력하고 _db 에 저장
                //
                //   ★ 서버가 꺼져 있으면 serverSelectionTimeoutMS(3초) 뒤에 TimeoutException
                // ═══════════════════════════════════════
                
                //[내 코드]
                var client = new MongoClient(config);
                IMongoDatabase db = client.GetDatabase(DB_NAME);
                await db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Mongo] 연결 성공 — {DB_NAME}");
                Console.ResetColor();

                _db = db;


                //[교수님 코드]
                //나랑 같음!


#pragma warning disable CS0162   // TODO 1 을 채우면 여기까지 옵니다
                // ── 인덱스 만들기 (완성본) ──
                await EnsureIndexesAsync();
                return true;
#pragma warning restore CS0162
            }
            catch (NotImplementedException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Mongo] 연결 실패 — {ex.GetType().Name}");
                Console.WriteLine("        MongoDB 없이 시작합니다. 판 로그는 남지 않습니다. (Windows : 서비스 MongoDB 확인)");
                Console.ResetColor();
                return false;
            }
        }

        /// <summary>
        /// 인덱스 만들기 (완성본) — 이미 있으면 그냥 지나갑니다
        ///
        ///   ① match_id 는 겹치면 안 됨 (unique)  → 같은 판 로그를 두 번 넣으면 11000 에러
        ///   ② players.nickname + ended_at 내림차순 → "홍길동의 최근 판" 을 빨리
        ///
        ///   MySQL 의 CREATE INDEX 와 같은 일입니다. 없으면 컬렉션 전체를 훑습니다(COLLSCAN).
        /// </summary>
        private static async Task EnsureIndexesAsync()
        {
            var keys = Builders<MatchLog>.IndexKeys;
            await Logs.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<MatchLog>(keys.Ascending(x => x.MatchId),
                    new CreateIndexOptions { Unique = true, Name = "uq_match_id" }),
                new CreateIndexModel<MatchLog>(keys.Ascending("players.nickname").Descending(x => x.EndedAt),
                    new CreateIndexOptions { Name = "ix_player_recent" }),
            });
        }
    }
}
