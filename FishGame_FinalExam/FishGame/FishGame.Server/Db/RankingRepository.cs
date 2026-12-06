using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;

namespace FishGame.Server
{
    // 랭킹 한 줄
    public class RankRow
    {
        public int Rank { get; set; }
        public string Nickname { get; set; } = "";
        public int Score { get; set; }
    }

    // 랭킹 원본 읽기 (MySQL players.best_score)
    // Redis를 다시 채울 때, Redis가 죽었을 때 대신 씀
    // 랭킹에 나오는 사람 = 닉네임이 있고 한 판 이상 한 사람 (Redis에 들어가는 사람과 같게)
    public static class RankingRepository
    {
        // 전체 (Redis 다시 채우기용)
        public static async Task<List<RankRow>> AllAsync()
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT nickname, best_score FROM players " +
                "WHERE nickname IS NOT NULL AND play_count > 0", conn);

            var list = new List<RankRow>();

            await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new RankRow
                {
                    Nickname = reader.GetString(0),
                    Score = reader.GetInt32(1),
                });
            }

            return list;
        }

        // TOP count (점수 높은 순)
        // 같은 점수면 닉네임을 바이트로 비교해서 큰 쪽 먼저 -> Redis ZREVRANGE와 같은 순서
        public static async Task<List<RankRow>> TopAsync(int count)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT nickname, best_score FROM players " +
                "WHERE nickname IS NOT NULL AND play_count > 0 " +
                "ORDER BY best_score DESC, CAST(nickname AS BINARY) DESC " +
                "LIMIT @count", conn);
            cmd.Parameters.AddWithValue("@count", count);

            var list = new List<RankRow>();

            await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new RankRow
                {
                    Rank = list.Count + 1,   // 읽은 순서가 곧 순위
                    Nickname = reader.GetString(0),
                    Score = reader.GetInt32(1),
                });
            }

            return list;
        }
    }
}