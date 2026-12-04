using System;
using System.Threading.Tasks;
using MySqlConnector;

namespace FishGame.Server
{
    // players 테이블의 한 줄
    public class PlayerRecord
    {
        public int Id { get; set; }                     // player_id
        public string LoginId { get; set; } = "";       // login_id
        public string PasswordHash { get; set; } = "";  // password_hash
        public string? Nickname { get; set; }           // nickname (NULL이면 아직 없음)
    }

    // players 테이블을 다루는 곳. SQL은 여기에만 둠 (ClientSession에는 SQL 없음)
    // 모든 값은 파라미터(@이름)로 넣음 (문자열로 붙이면 SQL 인젝션)
    public static class PlayerRepository
    {
        // 아이디로 찾기 (없으면 null)
        public static async Task<PlayerRecord?> FindByLoginIdAsync(string loginId)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT player_id, login_id, password_hash, nickname FROM players WHERE login_id = @id", conn);
            cmd.Parameters.AddWithValue("@id", loginId);

            await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return null;

            return new PlayerRecord
            {
                Id = reader.GetInt32(0),
                LoginId = reader.GetString(1),
                PasswordHash = reader.GetString(2),
                Nickname = reader.IsDBNull(3) ? null : reader.GetString(3),
            };
        }

        // 가입 -> 새 player_id
        // 같은 아이디가 있으면 1062 예외. 잡는 건 부르는 쪽(ClientSession)
        public static async Task<int> CreateAsync(string loginId, string passwordHash)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "INSERT INTO players (login_id, password_hash) VALUES (@id, @hash)", conn);
            cmd.Parameters.AddWithValue("@id", loginId);
            cmd.Parameters.AddWithValue("@hash", passwordHash);

            await cmd.ExecuteNonQueryAsync();
            return (int)cmd.LastInsertedId;
        }

        // 이 닉네임을 누가 쓰고 있나
        public static async Task<bool> NicknameExistsAsync(string nickname)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM players WHERE nickname = @nick", conn);
            cmd.Parameters.AddWithValue("@nick", nickname);

            long count = Convert.ToInt64(await cmd.ExecuteScalarAsync());   // COUNT는 long
            return count > 0;
        }

        // 닉네임 정하기 (아직 없을 때만) -> 바뀌었으면 true
        // 같은 닉네임이 있으면 1062 예외. 잡는 건 부르는 쪽
        public static async Task<bool> SetNicknameAsync(int playerId, string nickname)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "UPDATE players SET nickname = @nick WHERE player_id = @pid AND nickname IS NULL", conn);
            cmd.Parameters.AddWithValue("@nick", nickname);
            cmd.Parameters.AddWithValue("@pid", playerId);

            int changed = await cmd.ExecuteNonQueryAsync();   // 바뀐 줄 수
            return changed == 1;
        }

        // 접속 시각 기록
        public static async Task TouchLoginAsync(int playerId)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "UPDATE players SET last_login_at = NOW() WHERE player_id = @pid", conn);
            cmd.Parameters.AddWithValue("@pid", playerId);

            await cmd.ExecuteNonQueryAsync();
        }
    }
}