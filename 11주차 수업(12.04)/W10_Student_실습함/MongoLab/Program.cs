using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using MongoDB.Driver;

namespace MongoLab
{
    /// <summary>
    /// ═══════════════════════════════════════════════════════════
    ///  예제 M — MongoDB 를 C# 으로
    ///
    ///  8주차 예제 I(SqlLab) · 9주차 예제 R(RedisLab)과 같은 연습장입니다.
    ///  완성본이니 고치지 말고, 메뉴를 하나씩 실행하면서 아래 코드를 읽으세요.
    ///
    ///  ── 이름 짝짓기 ──
    ///
    ///      MySQL           MongoDB
    ///      ─────────────   ──────────────────────────────────────
    ///      데이터베이스     데이터베이스
    ///      테이블           컬렉션 (collection)
    ///      한 줄            문서 (document) — JSON 모양, 칸이 문서마다 달라도 됨
    ///      칸               필드 (field)
    ///      기본키 id        _id (넣지 않으면 ObjectId 가 자동으로)
    ///      SQL 문장         메서드 + 필터 문서  { "nickname": "홍길동" }
    ///
    ///  ── 먼저 할 것 ──
    ///      MongoDB 서버를 켜 둡니다 (기본 포트 27017). 설치하면 서비스 MongoDB 로 켜져 있습니다.
    ///      이 연습장은 battlearena_lab 데이터베이스만 씁니다. 게임 서버(battlearena)는 건드리지 않습니다.
    /// ═══════════════════════════════════════════════════════════
    /// </summary>
    public static class Program
    {
        /// <summary>
        /// MongoDB 주소 — 연결 문자열
        ///   serverSelectionTimeoutMS=3000 : 서버를 못 찾으면 3초 만에 포기 (기본은 30초!)
        /// </summary>
        private const string MONGO = "mongodb://127.0.0.1:27017/?serverSelectionTimeoutMS=3000";

        // ★ MongoClient 는 하나 — 안에 커넥션 풀이 있어서 끝까지 같이 씁니다 (Redis 의 ConnectionMultiplexer 처럼)
        private static readonly MongoClient _client = new MongoClient(MONGO);
        private static readonly IMongoDatabase _db = _client.GetDatabase("battlearena_lab");

        public static async Task Main()
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.InputEncoding  = Encoding.UTF8;

            while (true)
            {
                Console.WriteLine();
                Console.WriteLine("╔══════════════════════════════════════════════╗");
                Console.WriteLine("║   예제 M — MongoDB 를 C# 으로                  ║");
                Console.WriteLine("╚══════════════════════════════════════════════╝");
                Console.WriteLine("  1. 연결 확인                 ping");
                Console.WriteLine("  2. 문서 넣기                 InsertOne · _id");
                Console.WriteLine("  3. 모양이 달라도 된다         스키마 없음");
                Console.WriteLine("  4. 찾기 · 정렬 · 제한         Find · Sort · Limit");
                Console.WriteLine("  5. ★ 배열 안 찾기 (판 로그)   players.nickname");
                Console.WriteLine("  6. 고치기                    $inc · $push · $set");
                Console.WriteLine("  7. C# 클래스로 받기           [BsonElement] · 모르는 칸");
                Console.WriteLine("  8. 인젝션                    문자열 필터 vs Builders");
                Console.WriteLine("  9. 인덱스 · 중복              COLLSCAN → IXSCAN · 11000");
                Console.WriteLine("  0. 종료");
                Console.Write("  > ");

                string? key = Console.ReadLine()?.Trim();
                Console.WriteLine();

                try
                {
                    switch (key)
                    {
                        case "1": await Step1_PingAsync();       break;
                        case "2": await Step2_InsertAsync();     break;
                        case "3": await Step3_SchemaFreeAsync(); break;
                        case "4": await Step4_FindAsync();       break;
                        case "5": await Step5_ArrayAsync();      break;
                        case "6": await Step6_UpdateAsync();     break;
                        case "7": await Step7_ClassAsync();      break;
                        case "8": await Step8_InjectionAsync();  break;
                        case "9": await Step9_IndexAsync();      break;
                        case "0": case null: return;
                        default:  Console.WriteLine("  번호를 다시 고르세요."); break;
                    }
                }
                catch (TimeoutException)
                {
                    Console.WriteLine("  [시간 초과] MongoDB 서버를 찾지 못했습니다. 서비스 MongoDB 가 켜져 있는지 확인하세요.");
                }
                catch (MongoException ex)
                {
                    Console.WriteLine($"  [MongoDB 에러] {ex.GetType().Name} : {ex.Message.Split('\n')[0]}");
                }
            }
        }

        // ═══════════════════════════════════════════════════════════
        // 1. 연결 확인
        //
        //   mongosh                           C#
        //   ───────────────────────────────   ─────────────────────────────────────────────
        //   (mongosh 실행)                     new MongoClient(주소)        ← 아직 안 붙음
        //   use battlearena_lab                client.GetDatabase("battlearena_lab")
        //   db.runCommand({ ping: 1 })         db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1))
        //
        //   ★ new MongoClient 는 연결을 "약속" 만 합니다. 첫 명령을 보낼 때 진짜 붙습니다.
        //     그래서 서버가 꺼져 있어도 new MongoClient 는 성공하고, ping 에서 3초 뒤 TimeoutException.
        // ═══════════════════════════════════════════════════════════
        private static async Task Step1_PingAsync()
        {
            Cmd("db.runCommand({ ping: 1 })");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            BsonDocument r = await _db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
            Console.WriteLine($"  → {r.ToJson()}   ({sw.ElapsedMilliseconds}ms — 처음엔 연결하느라 느림)");

            sw.Restart();
            await _db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));
            Console.WriteLine($"  두 번째 ping : {sw.Elapsed.TotalMilliseconds:0.0}ms   (풀에 연결이 있어서 빠름)");

            Cmd("db.version()");
            BsonDocument info = await _db.RunCommandAsync<BsonDocument>(new BsonDocument("buildInfo", 1));
            Console.WriteLine($"  → MongoDB {info["version"]}");
        }

        // ═══════════════════════════════════════════════════════════
        // 2. 문서 넣기
        //
        //   SQL     INSERT INTO players (nickname, best) VALUES ('홍길동', 23);
        //   mongosh db.players.insertOne({ nickname: "홍길동", best: 23 })
        //   C#      await col.InsertOneAsync(new BsonDocument { { "nickname", "홍길동" }, { "best", 23 } });
        //
        //   ★ CREATE TABLE 이 없습니다. 처음 넣는 순간 컬렉션이 생깁니다.
        //   ★ _id 를 안 넣으면 드라이버가 ObjectId 를 만들어 넣습니다 — 12바이트, 앞 4바이트가 만든 시각
        //     (MySQL 의 AUTO_INCREMENT 대신. 서버 여러 대가 동시에 만들어도 겹치지 않게)
        // ═══════════════════════════════════════════════════════════
        private static async Task Step2_InsertAsync()
        {
            await _db.DropCollectionAsync("players");
            IMongoCollection<BsonDocument> col = _db.GetCollection<BsonDocument>("players");

            var doc = new BsonDocument { { "nickname", "홍길동" }, { "best", 23 } };
            Cmd("db.players.insertOne({ nickname: \"홍길동\", best: 23 })");
            await col.InsertOneAsync(doc);

            ObjectId id = doc["_id"].AsObjectId;
            Console.WriteLine($"  넣은 뒤 doc 에 _id 가 생김 → {id}");
            Console.WriteLine($"  ObjectId 안의 만든 시각  → {id.CreationTime.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            Console.WriteLine($"  저장된 모양 → {doc.ToJson()}");

            Cmd("db.players.insertMany([ … 4명 ])");
            await col.InsertManyAsync(new[]
            {
                new BsonDocument { { "nickname", "김철수" }, { "best", 12 } },
                new BsonDocument { { "nickname", "이영희" }, { "best", 21 } },
                new BsonDocument { { "nickname", "최강자" }, { "best", 30 } },
                new BsonDocument { { "nickname", "새내기" }, { "best", 1 } },
            });
            Console.WriteLine($"  → players 컬렉션 {await col.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty)}개");
        }

        // ═══════════════════════════════════════════════════════════
        // 3. 모양이 달라도 된다 — 스키마 없음
        //
        //   같은 컬렉션에 칸이 다른 문서를 넣어도 MongoDB 는 아무 말 안 합니다.
        //   MySQL 이라면 ALTER TABLE 로 칸을 먼저 만들어야 합니다.
        //
        //   ★ 편하지만, 오타(nickanme)도 그냥 들어갑니다. 지켜 주는 건 우리 코드뿐.
        // ═══════════════════════════════════════════════════════════
        private static async Task Step3_SchemaFreeAsync()
        {
            await _db.DropCollectionAsync("events");
            var col = _db.GetCollection<BsonDocument>("events");

            Cmd("db.events.insertMany([ 줍기 · 선두 · 채팅 ])   ← 셋 다 모양이 다름");
            await col.InsertManyAsync(new[]
            {
                new BsonDocument { { "t", 3.5 }, { "type", "pickup" }, { "who", "홍길동" }, { "item", "gem" }, { "points", 5 }, { "x", 120 }, { "y", 80 } },
                new BsonDocument { { "t", 3.5 }, { "type", "lead" },   { "who", "홍길동" }, { "score", 5 } },
                new BsonDocument { { "t", 9.5 }, { "type", "chat" },   { "who", "김철수" }, { "text", "ㅋㅋ" }, { "to", new BsonArray { "홍길동", "이영희" } } },
                new BsonDocument { { "t", 12.0 }, { "type", "pickup" }, { "who", "김철수" }, { "item", "coin" }, { "points", 1 }, { "nickanme", "오타" } },
            });

            Cmd("db.events.find()");
            foreach (BsonDocument d in await col.Find(FilterDefinition<BsonDocument>.Empty).ToListAsync())
            {
                d.Remove("_id");
                Console.WriteLine($"  {d.ToJson()}");
            }
            Console.WriteLine();
            Console.WriteLine("  ← 마지막 줄의 nickanme(오타)도 아무 에러 없이 들어갔습니다.");
        }

        // ═══════════════════════════════════════════════════════════
        // 4. 찾기 · 정렬 · 제한  (2번을 먼저 실행)
        //
        //   SQL     SELECT * FROM players WHERE best > 20 ORDER BY best DESC LIMIT 2;
        //   mongosh db.players.find({ best: { $gt: 20 } }).sort({ best: -1 }).limit(2)
        //   C#      col.Find(Builders<BsonDocument>.Filter.Gt("best", 20))
        //              .Sort(Builders<BsonDocument>.Sort.Descending("best")).Limit(2).ToListAsync()
        //
        //   비교 연산자 : $eq(=)  $ne(≠)  $gt(>)  $gte(≥)  $lt(<)  $lte(≤)  $in(IN)
        //   ★ 없으면 FirstOrDefaultAsync() → null (8주차 ReadAsync false · 9주차 nil 과 같음)
        // ═══════════════════════════════════════════════════════════
        private static async Task Step4_FindAsync()
        {
            var col = _db.GetCollection<BsonDocument>("players");
            var F = Builders<BsonDocument>.Filter;
            var S = Builders<BsonDocument>.Sort;

            Cmd("db.players.find({ nickname: \"홍길동\" })");
            BsonDocument? one = await col.Find(F.Eq("nickname", "홍길동")).FirstOrDefaultAsync();
            if (one == null) { Console.WriteLine("  없습니다. 2번을 먼저 실행하세요."); return; }
            Console.WriteLine($"  → {one["nickname"]} · best {one["best"]}");

            Cmd("db.players.find({ best: { $gt: 20 } }).sort({ best: -1 }).limit(2)");
            foreach (var d in await col.Find(F.Gt("best", 20)).Sort(S.Descending("best")).Limit(2).ToListAsync())
                Console.WriteLine($"  → {d["nickname"]} {d["best"]}");

            Cmd("db.players.find({ nickname: \"박민수\" })");
            BsonDocument? none = await col.Find(F.Eq("nickname", "박민수")).FirstOrDefaultAsync();
            Console.WriteLine($"  → {(none == null ? "null (없음)" : none.ToJson())}");

            Cmd("db.players.countDocuments({ best: { $lt: 20 } })");
            Console.WriteLine($"  → {await col.CountDocumentsAsync(F.Lt("best", 20))}");
        }

        // ═══════════════════════════════════════════════════════════
        // 5. ★ 배열 안 찾기 — 판 로그 (TODO 3 의 원본)
        //
        //   판 문서 하나에 참가자(players)를 배열로 품습니다(임베드).
        //   { round: 1, players: [ { nickname: "홍길동", score: 23 }, { nickname: "김철수", score: 12 } ] }
        //
        //   "홍길동이 참가한 판" → { "players.nickname": "홍길동" }
        //   점(.)으로 배열 원소 안의 칸을 가리킵니다. 원소 중 하나라도 맞으면 그 문서가 나옵니다.
        //
        //   MySQL 이라면 matches · match_results 두 테이블을 JOIN 해야 하는 질문입니다.
        // ═══════════════════════════════════════════════════════════
        private static async Task Step5_ArrayAsync()
        {
            await _db.DropCollectionAsync("matches");
            var col = _db.GetCollection<BsonDocument>("matches");
            BsonDocument P(string n, int s, int r) => new BsonDocument { { "nickname", n }, { "score", s }, { "ranking", r } };

            await col.InsertManyAsync(new[]
            {
                new BsonDocument { { "round", 1 }, { "players", new BsonArray { P("홍길동", 23, 1), P("김철수", 12, 2) } } },
                new BsonDocument { { "round", 2 }, { "players", new BsonArray { P("이영희", 21, 1), P("김철수", 9, 2) } } },
                new BsonDocument { { "round", 3 }, { "players", new BsonArray { P("최강자", 30, 1), P("홍길동", 18, 2), P("이영희", 5, 3) } } },
            });
            Console.WriteLine("  판 3개를 넣었습니다 (판마다 참가자 배열).");

            var F = Builders<BsonDocument>.Filter;
            Cmd("db.matches.find({ \"players.nickname\": \"홍길동\" }).sort({ round: -1 })");
            foreach (var d in await col.Find(F.Eq("players.nickname", "홍길동")).Sort(Builders<BsonDocument>.Sort.Descending("round")).ToListAsync())
            {
                var me = d["players"].AsBsonArray.Select(x => x.AsBsonDocument).First(x => x["nickname"] == "홍길동");
                Console.WriteLine($"  → {d["round"]}판 · {me["ranking"]}위 · {me["score"]}점   (참가 {d["players"].AsBsonArray.Count}명)");
            }

            Cmd("db.matches.find({ players: { $elemMatch: { nickname: \"김철수\", score: { $gt: 10 } } } })");
            foreach (var d in await col.Find(F.ElemMatch<BsonValue>("players", new BsonDocument { { "nickname", "김철수" }, { "score", new BsonDocument("$gt", 10) } })).ToListAsync())
                Console.WriteLine($"  → {d["round"]}판   (김철수가 10점 넘게 받은 판)");
        }

        // ═══════════════════════════════════════════════════════════
        // 6. 고치기  (2번을 먼저 실행)
        //
        //   SQL     UPDATE players SET best = best + 5 WHERE nickname = '홍길동';
        //   mongosh db.players.updateOne({ nickname: "홍길동" }, { $inc: { best: 5 } })
        //   C#      col.UpdateOneAsync(F.Eq("nickname", "홍길동"), U.Inc("best", 5))
        //
        //   $set (값 바꾸기) · $inc (더하기, 원자적) · $push (배열에 추가) · $unset (칸 지우기)
        //   ★ 결과 : MatchedCount(찾은 수) · ModifiedCount(바꾼 수) — 0 이면 "WHERE 에 맞는 게 없음" (8주차와 같음)
        // ═══════════════════════════════════════════════════════════
        private static async Task Step6_UpdateAsync()
        {
            var col = _db.GetCollection<BsonDocument>("players");
            var F = Builders<BsonDocument>.Filter;
            var U = Builders<BsonDocument>.Update;

            Cmd("db.players.updateOne({ nickname: \"홍길동\" }, { $inc: { best: 5 }, $push: { titles: \"첫 승\" } })");
            UpdateResult r = await col.UpdateOneAsync(F.Eq("nickname", "홍길동"), U.Inc("best", 5).Push("titles", "첫 승"));
            Console.WriteLine($"  → 찾음 {r.MatchedCount} · 바꿈 {r.ModifiedCount}");
            var d = await col.Find(F.Eq("nickname", "홍길동")).FirstOrDefaultAsync();
            if (d != null) { d.Remove("_id"); Console.WriteLine($"  → {d.ToJson()}   ← titles 칸이 새로 생김"); }

            Cmd("db.players.updateOne({ nickname: \"박민수\" }, { $set: { best: 99 } })");
            UpdateResult r2 = await col.UpdateOneAsync(F.Eq("nickname", "박민수"), U.Set("best", 99));
            Console.WriteLine($"  → 찾음 {r2.MatchedCount} · 바꿈 {r2.ModifiedCount}   ← 에러가 아닙니다. 없으면 0");
        }

        // ═══════════════════════════════════════════════════════════
        // 7. C# 클래스로 받기  (3번 · 5번을 먼저 실행)
        //
        //   BsonDocument 대신 내 클래스로 받으면 d["score"] 대신 d.Score — 오타를 컴파일러가 잡아 줍니다.
        //   [BsonElement("nickname")] : 문서 칸 이름 ↔ C# 속성 이름
        //
        //   ★ 문서에 클래스에 없는 칸이 있으면? → FormatException (실제로 확인)
        //     [BsonIgnoreExtraElements] 를 붙이면 모르는 칸은 무시합니다.
        //     스키마 없는 DB 를 타입 있는 언어로 읽을 때 꼭 만나는 문제입니다.
        // ═══════════════════════════════════════════════════════════
        private static async Task Step7_ClassAsync()
        {
            Cmd("db.events.find({ type: \"pickup\" })   → class PickupStrict (모르는 칸에 엄격)");
            try
            {
                var strict = await _db.GetCollection<PickupStrict>("events").Find(x => x.Type == "pickup").ToListAsync();
                Console.WriteLine($"  → {strict.Count}개");
            }
            catch (FormatException ex)
            {
                Console.WriteLine($"  → FormatException : {ex.Message.Split('\n')[0]}");
            }

            Cmd("같은 질문 → class Pickup  ([BsonIgnoreExtraElements])");
            var list = await _db.GetCollection<Pickup>("events").Find(x => x.Type == "pickup").ToListAsync();
            foreach (var p in list)
                Console.WriteLine($"  → {p.T,4}s {p.Who} {p.Item} +{p.Points}");
        }

        // ═══════════════════════════════════════════════════════════
        // 8. 인젝션 — 필터를 문자열로 조립하면  (2번을 먼저 실행)
        //
        //   C# 드라이버는 필터를 JSON 문자열로도 받습니다 : col.Find("{ nickname: '홍길동' }")
        //   그런데 사용자 입력을 문자열에 이어 붙이면, 입력이 "값" 이 아니라 "조건" 이 됩니다.
        //
        //   ✗ "{ nickname: " + 입력 + " }"   입력 = { $ne: '' }  →  { nickname: { $ne: '' } }  →  "닉네임이 빈 문자열이 아닌 사람" = 전원
        //   ✓ Builders<…>.Filter.Eq("nickname", 입력)            →  입력 글자 그대로를 찾음
        //
        //   SQL 인젝션(8주차)과 원리가 같습니다. 이름만 NoSQL 인젝션.
        //   (참고 : 따옴표로 감싼 '...' + 입력 + '...' 에 칸을 덧붙이는 공격은 드라이버가 "같은 칸 두 번" 에러로 막았습니다 — 실제로 확인)
        // ═══════════════════════════════════════════════════════════
        private static async Task Step8_InjectionAsync()
        {
            var col = _db.GetCollection<BsonDocument>("players");
            string input = "{ $ne: '' }";
            Console.WriteLine($"  닉네임 입력칸에 들어온 값 : {input}");

            string unsafeFilter = "{ nickname: " + input + " }";
            Cmd($"✗ col.Find(\"{unsafeFilter}\")");
            var bad = await col.Find(unsafeFilter).ToListAsync();
            Console.WriteLine($"  → {bad.Count}명 : {string.Join(", ", bad.Select(d => d["nickname"]))}   ← 전원이 나옴");

            Cmd("✓ col.Find(Builders<BsonDocument>.Filter.Eq(\"nickname\", input))");
            var good = await col.Find(Builders<BsonDocument>.Filter.Eq("nickname", input)).ToListAsync();
            Console.WriteLine($"  → {good.Count}명   ← \"{input}\" 라는 이름의 사람은 없음");
        }

        // ═══════════════════════════════════════════════════════════
        // 9. 인덱스와 중복  (5번을 먼저 실행)
        //
        //   mongosh db.matches.find({ "players.nickname": "홍길동" }).explain()
        //     인덱스 없음 → COLLSCAN (컬렉션 전부 훑기)       ← MySQL EXPLAIN 의 type ALL
        //     인덱스 있음 → IXSCAN  (인덱스로 바로)           ← MySQL 의 type ref
        //
        //   db.matches.createIndex({ "players.nickname": 1 })              배열 안 칸에도 인덱스가 됨
        //   db.matches.createIndex({ round: 1 }, { unique: true })         겹치면 11000 (MySQL 1062)
        // ═══════════════════════════════════════════════════════════
        private static async Task Step9_IndexAsync()
        {
            var col = _db.GetCollection<BsonDocument>("matches");
            await col.Indexes.DropAllAsync();

            Cmd("db.matches.find({ \"players.nickname\": \"홍길동\" }).explain()");
            Console.WriteLine($"  → {await PlanAsync()}");

            Cmd("db.matches.createIndex({ \"players.nickname\": 1 })");
            string name = await col.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("players.nickname")));
            Console.WriteLine($"  → {name}");

            Cmd("같은 질문 다시 .explain()");
            Console.WriteLine($"  → {await PlanAsync()}");

            Cmd("db.matches.createIndex({ round: 1 }, { unique: true })  →  round 1 을 하나 더 넣기");
            await col.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("round"), new CreateIndexOptions { Unique = true }));
            try
            {
                await col.InsertOneAsync(new BsonDocument { { "round", 1 } });
                Console.WriteLine("  → 들어갔습니다 (5번을 먼저 실행하세요)");
            }
            catch (MongoWriteException ex)
            {
                Console.WriteLine($"  → MongoWriteException · {ex.WriteError.Category} · 코드 {ex.WriteError.Code}   ← 8주차 1062 와 같은 역할");
            }

            async Task<string> PlanAsync()
            {
                var cmd = new BsonDocument
                {
                    { "explain", new BsonDocument { { "find", "matches" }, { "filter", new BsonDocument("players.nickname", "홍길동") } } },
                    { "verbosity", "queryPlanner" },
                };
                BsonDocument r = await _db.RunCommandAsync<BsonDocument>(cmd);
                BsonDocument plan = r["queryPlanner"]["winningPlan"].AsBsonDocument;
                return plan.Contains("inputStage") ? $"{plan["stage"]} ← {plan["inputStage"]["stage"]}" : plan["stage"].AsString;
            }
        }

        /// <summary>지금 보내는 명령을 mongosh 모양으로 보여 줍니다</summary>
        private static void Cmd(string command)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"  mongo> {command}");
            Console.ResetColor();
        }
    }

    // ── 7번용 클래스 ──

    /// <summary>모르는 칸이 있으면 에러 (기본 동작)</summary>
    public class PickupStrict
    {
        public ObjectId Id { get; set; }
        [BsonElement("t")]      public double T      { get; set; }
        [BsonElement("type")]   public string Type   { get; set; } = "";
        [BsonElement("who")]    public string Who    { get; set; } = "";
        [BsonElement("item")]   public string Item   { get; set; } = "";
        [BsonElement("points")] public int    Points { get; set; }
    }

    /// <summary>모르는 칸(x, y, 오타 …)은 무시</summary>
    [BsonIgnoreExtraElements]
    public class Pickup
    {
        public ObjectId Id { get; set; }
        [BsonElement("t")]      public double T      { get; set; }
        [BsonElement("type")]   public string Type   { get; set; } = "";
        [BsonElement("who")]    public string Who    { get; set; } = "";
        [BsonElement("item")]   public string Item   { get; set; } = "";
        [BsonElement("points")] public int    Points { get; set; }
    }
}
