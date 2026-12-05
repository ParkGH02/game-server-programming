using System;
using System.Threading.Tasks;
using MongoDB.Bson;
using MongoDB.Driver;

namespace FishGame.Server
{
    // MongoDB 연결 담당 (판 로그용)
    // MongoClient는 하나만 만들어서 끝까지 같이 씀 (안에 커넥션 풀이 있음)
    // 시작 때 못 붙어도 클라이언트는 버리지 않음 -> MongoDB가 나중에 켜지면 서버 재시작 없이 다시 붙음
    // MongoDB가 죽어도 게임은 계속, 판 로그만 안 남음
    public static class MongoStore
    {
        public const string DB_NAME = "fishgame";
        public const string LOGS_NAME = "fish_logs";

        private static IMongoDatabase? _db;
        private static bool _indexReady = false;

        // 설정이 있어서 클라이언트를 만들었나 (실제로 붙는지는 명령을 보낼 때 앎)
        public static bool IsAvailable => _db != null;

        // 판 로그 컬렉션 (MySQL의 테이블 자리)
        public static IMongoCollection<FishLog> Logs => _db!.GetCollection<FishLog>(LOGS_NAME);

        // 서버 시작 때 한 번: 클라이언트 만들기 -> ping -> 인덱스 -> 판 로그 개수
        public static async Task ConnectAsync()
        {
            if (Db.MongoConfig.Length == 0)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("[Mongo] dbsettings.json에 \"Mongo\" 없음 : MongoDB 없이 시작 (판 로그 안 남음)");
                Console.ResetColor();
                return;
            }

            // 1. 클라이언트 (아직 연결 안 함, 첫 명령 때 붙음)
            var client = new MongoClient(Db.MongoConfig);
            _db = client.GetDatabase(DB_NAME);

            try
            {
                // 2. ping으로 진짜 붙는지 확인 (꺼져 있으면 serverSelectionTimeoutMS 3초 뒤 TimeoutException)
                await _db.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1));

                // 3. 인덱스 + 개수
                await EnsureIndexesAsync();
                long count = await Logs.CountDocumentsAsync(FilterDefinition<FishLog>.Empty);

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[Mongo] 연결 성공 : {DB_NAME} (판 로그 {count}개)");
                Console.ResetColor();
            }
            catch (Exception ex) when (ex is TimeoutException || ex is MongoException)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[Mongo] 지금은 연결 안 됨 ({ex.GetType().Name}) : 게임은 그대로, 판 로그만 안 남음");
                Console.WriteLine("        -> 서비스(MongoDB)를 켜면 서버 재시작 없이 다시 붙음");
                Console.ResetColor();
            }
        }

        // 인덱스 만들기 (한 번만, 이미 있으면 그냥 지나감)
        // 시작 때 못 붙었으면 첫 저장 때 다시 부름
        // 1. gid 유니크 -> 같은 판 로그를 두 번 넣으면 11000 에러 (MySQL 1062와 같음)
        // 2. players.nickname + ended_at 내림차순 -> "이 사람의 최근 판"을 빨리 (없으면 컬렉션 전체를 훑음)
        public static async Task EnsureIndexesAsync()
        {
            if (_indexReady) return;

            var keys = Builders<FishLog>.IndexKeys;
            await Logs.Indexes.CreateManyAsync(new[]
            {
                new CreateIndexModel<FishLog>(keys.Ascending(x => x.Gid),
                    new CreateIndexOptions { Unique = true, Name = "uq_gid" }),
                new CreateIndexModel<FishLog>(keys.Ascending("players.nickname").Descending(x => x.EndedAt),
                    new CreateIndexOptions { Name = "ix_player_recent" }),
            });

            _indexReady = true;
        }
    }
}