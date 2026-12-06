using System;
using System.IO;
using System.Threading.Tasks;
using MySqlConnector;
using Newtonsoft.Json;

namespace FishGame.Server
{
    // DB 연결 담당
    // 연결 문자열은 코드에 안 쓰고 dbsettings.json에서 읽음 (비번이 GitHub에 안 올라가게)
    // 연결은 쓸 때 열고 다 쓰면 바로 닫음 (await using). 닫은 연결은 MySqlConnector가 모아 뒀다가 다시 줌(커넥션 풀)
    public static class Db
    {
        private const string SETTINGS_FILE = "dbsettings.json";

        public static string ConnectionString { get; private set; } = "";
        public static string MongoConfig { get; private set; } = "";   // 10단계 MongoDB (없으면 빈 문자열)
        public static string RedisConfig { get; private set; } = "";   // 11단계 Redis "주소:포트" (없으면 빈 문자열)

        // 시작할 때 연결 확인에 성공했나 (실패면 로그인, 가입을 막음)
        public static bool IsAvailable { get; private set; }

        private class Settings
        {
            public string ConnectionString { get; set; } = "";
            public string Mongo { get; set; } = "";
            public string Redis { get; set; } = "";
        }

        // 설정 파일 읽기 (실행 폴더에 있어야 함)
        public static bool LoadSettings()
        {
            string path = Path.Combine(AppContext.BaseDirectory, SETTINGS_FILE);

            if (!File.Exists(path))
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[DB] {SETTINGS_FILE} 없음 : dbsettings.sample.json을 복사해서 비번을 적고 다시 빌드");
                Console.ResetColor();
                return false;
            }

            Settings? s = JsonConvert.DeserializeObject<Settings>(File.ReadAllText(path));
            ConnectionString = s?.ConnectionString ?? "";
            MongoConfig = s?.Mongo ?? "";
            RedisConfig = s?.Redis ?? "";
            return ConnectionString.Length > 0;
        }

        // 연결 하나 열어서 돌려줌. 받는 쪽은 await using으로 받기
        public static async Task<MySqlConnection> OpenAsync()
        {
            var conn = new MySqlConnection(ConnectionString);
            await conn.OpenAsync();
            return conn;
        }

        // 서버 시작 때 DB가 살아 있는지 확인 (SELECT VERSION())
        public static async Task<bool> CheckAsync()
        {
            if (!LoadSettings())
            {
                IsAvailable = false;
                return false;
            }

            try
            {
                await using MySqlConnection conn = await OpenAsync();
                await using var cmd = new MySqlCommand("SELECT VERSION()", conn);
                object? version = await cmd.ExecuteScalarAsync();

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[DB] 연결 성공 : MySQL {version}");
                Console.ResetColor();

                IsAvailable = true;
            }
            catch (MySqlException ex)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[DB] 연결 실패 ({ex.Number}) {ex.Message}");
                Console.WriteLine(ex.Number switch
                {
                    1045 => "     -> 아이디나 비밀번호가 틀림. dbsettings.json 확인",
                    1049 => "     -> DB가 없음. Database/00_setup.sql을 먼저 실행",
                    1042 => "     -> MySQL 서버가 꺼져 있음. 서비스, 포트(3307) 확인",
                    _ => "     -> 에러 번호로 원인 찾기",
                });
                Console.WriteLine("     DB 없이 시작함 (로그인, 가입, 전적 저장이 안 됨)");
                Console.ResetColor();

                IsAvailable = false;
            }

            return IsAvailable;
        }
    }
}