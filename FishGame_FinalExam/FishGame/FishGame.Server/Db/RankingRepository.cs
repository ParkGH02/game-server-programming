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

        // 내 순위와 점수 (랭킹에 없으면 null)
        // 1. 내 최고 점수 찾기 -> 2. 나보다 앞에 있는 사람 수 + 1
        // 같은 점수면 닉네임 바이트가 큰 쪽이 앞 -> Redis ZREVRANK와 같은 순위
        public static async Task<RankRow?> FindMeAsync(string nickname)
        {
            await using MySqlConnection conn = await Db.OpenAsync();

            // 1. 내 최고 점수 (한 판도 안 했으면 랭킹 대상 아님)
            await using var find = new MySqlCommand(
                "SELECT best_score FROM players WHERE nickname = @nick AND play_count > 0", conn);
            find.Parameters.AddWithValue("@nick", nickname);

            object? found = await find.ExecuteScalarAsync();
            if (found == null) return null;

            int score = Convert.ToInt32(found);

            // 2. 나보다 앞에 있는 사람 수
            await using var count = new MySqlCommand(
                "SELECT COUNT(*) FROM players " +
                "WHERE nickname IS NOT NULL AND play_count > 0 " +
                "AND (best_score > @score " +
                "     OR (best_score = @score AND CAST(nickname AS BINARY) > CAST(@nick AS BINARY)))", conn);
            count.Parameters.AddWithValue("@score", score);
            count.Parameters.AddWithValue("@nick", nickname);

            long ahead = Convert.ToInt64(await count.ExecuteScalarAsync());   // COUNT는 long

            return new RankRow { Rank = (int)ahead + 1, Nickname = nickname, Score = score };
        }

        // 랭킹에 몇 명
        public static async Task<long> CountAsync()
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT COUNT(*) FROM players WHERE nickname IS NOT NULL AND play_count > 0", conn);

            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
    }
}