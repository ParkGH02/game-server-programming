using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;

namespace FishGame.Server
{
    // 판 결과 중 한 사람 몫 (game_records 한 줄)
    public class GameEntry
    {
        public int DbId { get; set; }              // players.player_id (게임 안 번호 아님)
        public string Nickname { get; set; } = "";
        public int FinalScore { get; set; }
        public int Ranking { get; set; }
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int ItemsEaten { get; set; }
        public int BestScore { get; set; }         // 이번 판 죽기 전 최대 점수
    }

    // 판 하나 (games 한 줄 + game_records 여러 줄 + MongoDB 판 로그)
    public class GameRecord
    {
        public int RoomId { get; set; }
        public DateTime StartedAt { get; set; }
        public DateTime EndedAt { get; set; }
        public EndReason Reason { get; set; }
        public List<GameEntry> Entries { get; set; } = new();
        public List<LogEvent> Events { get; set; } = new();   // 판 안 사건 (MongoDB 판 로그로만 저장, MySQL에는 안 넣음)
    }

    // 판 결과 저장
    // SQL 3종류(games 넣기, game_records 넣기, players 누적 고치기)를 트랜잭션 하나로 묶음
    // 중간에 실패하면 전부 취소 -> "판만 있고 결과는 없는" 반쪽 기록이 안 생김
    public static class GameRepository
    {
        // 판 하나 저장 -> 새 판 번호(gid)
        public static async Task<int> SaveAsync(GameRecord game)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using MySqlTransaction tx = await conn.BeginTransactionAsync();

            try
            {
                // 1. 판
                await using var insertGame = new MySqlCommand(
                    "INSERT INTO games (started_at, ended_at, end_reason) VALUES (@start, @end, @reason)", conn, tx);
                insertGame.Parameters.AddWithValue("@start", game.StartedAt);
                insertGame.Parameters.AddWithValue("@end", game.EndedAt);
                insertGame.Parameters.AddWithValue("@reason", (int)game.Reason);
                await insertGame.ExecuteNonQueryAsync();

                int gid = (int)insertGame.LastInsertedId;

                foreach (GameEntry e in game.Entries)
                {
                    // 2. 한 사람 결과
                    await using var insertRecord = new MySqlCommand(
                        "INSERT INTO game_records (gid, player_id, final_score, ranking, kills, deaths, items_eaten, best_score) " +
                        "VALUES (@gid, @pid, @score, @rank, @kills, @deaths, @items, @best)", conn, tx);
                    insertRecord.Parameters.AddWithValue("@gid", gid);
                    insertRecord.Parameters.AddWithValue("@pid", e.DbId);
                    insertRecord.Parameters.AddWithValue("@score", e.FinalScore);
                    insertRecord.Parameters.AddWithValue("@rank", e.Ranking);
                    insertRecord.Parameters.AddWithValue("@kills", e.Kills);
                    insertRecord.Parameters.AddWithValue("@deaths", e.Deaths);
                    insertRecord.Parameters.AddWithValue("@items", e.ItemsEaten);
                    insertRecord.Parameters.AddWithValue("@best", e.BestScore);
                    await insertRecord.ExecuteNonQueryAsync();

                    // 3. 누적 (최고 점수는 더 클 때만)
                    await using var updatePlayer = new MySqlCommand(
                        "UPDATE players SET " +
                        "best_score = GREATEST(best_score, @best), " +
                        "total_kills = total_kills + @kills, " +
                        "total_deaths = total_deaths + @deaths, " +
                        "total_items = total_items + @items, " +
                        "play_count = play_count + 1 " +
                        "WHERE player_id = @pid", conn, tx);
                    updatePlayer.Parameters.AddWithValue("@best", e.BestScore);
                    updatePlayer.Parameters.AddWithValue("@kills", e.Kills);
                    updatePlayer.Parameters.AddWithValue("@deaths", e.Deaths);
                    updatePlayer.Parameters.AddWithValue("@items", e.ItemsEaten);
                    updatePlayer.Parameters.AddWithValue("@pid", e.DbId);
                    await updatePlayer.ExecuteNonQueryAsync();
                }

                // 4. 전부 됐으면 확정
                await tx.CommitAsync();
                return gid;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;   // 저장 큐가 실패를 알아야 다시 시도함
            }
        }
    }
}