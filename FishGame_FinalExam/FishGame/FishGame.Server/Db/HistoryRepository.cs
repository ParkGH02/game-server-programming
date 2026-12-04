using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;

namespace FishGame.Server
{
    // 누적 전적 (players의 누적 칸)
    public class PlayerStats
    {
        public int PlayCount { get; set; }
        public int BestScore { get; set; }
        public int TotalKills { get; set; }
        public int TotalDeaths { get; set; }
        public int TotalItems { get; set; }
    }

    // 최근 판 한 줄 (game_records + games)
    public class HistoryLine
    {
        public int Gid { get; set; }
        public DateTime EndedAt { get; set; }
        public int Ranking { get; set; }
        public int Players { get; set; }   // 그 판 인원
        public int FinalScore { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int ItemsEaten { get; set; }
    }

    // 전적 조회 (읽기만)
    public static class HistoryRepository
    {
        // 누적 (없으면 null)
        public static async Task<PlayerStats?> FindStatsAsync(int playerId)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT play_count, best_score, total_kills, total_deaths, total_items " +
                "FROM players WHERE player_id = @pid", conn);
            cmd.Parameters.AddWithValue("@pid", playerId);

            await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return null;

            return new PlayerStats
            {
                PlayCount = reader.GetInt32(0),
                BestScore = reader.GetInt32(1),
                TotalKills = reader.GetInt32(2),
                TotalDeaths = reader.GetInt32(3),
                TotalItems = reader.GetInt32(4),
            };
        }

        // 최근 판 count개 (최신순)
        // 인덱스 ix_game_records_player (player_id, gid)로 내 기록만 바로 찾음
        public static async Task<List<HistoryLine>> FindRecentAsync(int playerId, int count)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using var cmd = new MySqlCommand(
                "SELECT g.gid, g.ended_at, r.ranking, " +
                "       (SELECT COUNT(*) FROM game_records c WHERE c.gid = g.gid) AS players, " +
                "       r.final_score, r.kills, r.deaths, r.items_eaten " +
                "FROM game_records r " +
                "JOIN games g ON g.gid = r.gid " +
                "WHERE r.player_id = @pid " +
                "ORDER BY g.gid DESC " +
                "LIMIT @count", conn);
            cmd.Parameters.AddWithValue("@pid", playerId);
            cmd.Parameters.AddWithValue("@count", count);

            var list = new List<HistoryLine>();

            await using MySqlDataReader reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new HistoryLine
                {
                    Gid = reader.GetInt32(0),
                    EndedAt = reader.GetDateTime(1),
                    Ranking = reader.GetInt32(2),
                    Players = Convert.ToInt32(reader.GetInt64(3)),   // COUNT는 long
                    FinalScore = reader.GetInt32(4),
                    Kills = reader.GetInt32(5),
                    Deaths = reader.GetInt32(6),
                    ItemsEaten = reader.GetInt32(7),
                });
            }

            return list;
        }
    }
}
