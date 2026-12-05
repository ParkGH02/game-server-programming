using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace FishGame.Server
{
    // 판 로그 문서 (MongoDB에 이 모양 그대로 들어감)
    // { _id, gid, room_id, started_at, ended_at, end_reason, players: [ {...}, ... ], events: [ {...}, ... ] }
    // 판에 딸린 사람, 사건을 문서 하나에 품음(임베드). MySQL이면 테이블로 쪼갰을 것
    // [BsonIgnoreExtraElements]: 문서에 C#에 없는 칸이 있어도 에러 안 냄 (없으면 FormatException)
    [BsonIgnoreExtraElements]
    public class FishLog
    {
        [BsonId] public ObjectId Id { get; set; }
        [BsonElement("gid")] public int Gid { get; set; }                   // MySQL games.gid (두 DB를 잇는 번호)
        [BsonElement("room_id")] public int RoomId { get; set; }
        [BsonElement("started_at")] public DateTime StartedAt { get; set; } // MongoDB는 UTC로 저장
        [BsonElement("ended_at")] public DateTime EndedAt { get; set; }
        [BsonElement("end_reason")] public string EndReason { get; set; } = "";   // "TimeOver", "ScoreReached"
        [BsonElement("players")] public List<LogPlayer> Players { get; set; } = new();
        [BsonElement("events")] public List<LogEvent> Events { get; set; } = new();

        // 저장 큐의 판 기록 + MySQL 판 번호 -> 판 로그 문서
        public static FishLog From(GameRecord game, int gid)
        {
            return new FishLog
            {
                Gid = gid,
                RoomId = game.RoomId,
                StartedAt = game.StartedAt.ToUniversalTime(),
                EndedAt = game.EndedAt.ToUniversalTime(),
                EndReason = game.Reason.ToString(),
                Players = game.Entries.Select(e => new LogPlayer
                {
                    DbId = e.DbId,
                    Nickname = e.Nickname,
                    Score = e.FinalScore,
                    Ranking = e.Ranking,
                    Kills = e.Kills,
                    Deaths = e.Deaths,
                    Items = e.ItemsEaten,
                }).ToList(),
                Events = game.Events,
            };
        }
    }

    // 판 결과 중 한 사람
    [BsonIgnoreExtraElements]
    public class LogPlayer
    {
        [BsonElement("db_id")] public int DbId { get; set; }
        [BsonElement("nickname")] public string Nickname { get; set; } = "";
        [BsonElement("score")] public int Score { get; set; }
        [BsonElement("ranking")] public int Ranking { get; set; }
        [BsonElement("kills")] public int Kills { get; set; }
        [BsonElement("deaths")] public int Deaths { get; set; }
        [BsonElement("items")] public int Items { get; set; }
    }

    // 판 안의 사건 하나. 종류마다 쓰는 칸이 달라서 안 쓰는 칸은 null -> 문서에 안 들어감(BsonIgnoreIfNull)
    // type: item(아이템), kill(잡아먹기), respawn(부활), lead(1등 바뀜), join(들어옴), leave(나감)
    [BsonIgnoreExtraElements]
    public class LogEvent
    {
        [BsonElement("t")] public double T { get; set; }                  // 판 시작부터 몇 초
        [BsonElement("type")] public string Type { get; set; } = "";
        [BsonElement("who")] public string Who { get; set; } = "";
        [BsonElement("target"), BsonIgnoreIfNull] public string? Target { get; set; }   // kill: 먹힌 사람
        [BsonElement("x"), BsonIgnoreIfNull] public int? X { get; set; }
        [BsonElement("y"), BsonIgnoreIfNull] public int? Y { get; set; }
        [BsonElement("score"), BsonIgnoreIfNull] public int? Score { get; set; }        // 그때 점수
        [BsonElement("cover"), BsonIgnoreIfNull] public double? Cover { get; set; }     // kill: 덮은 비율
    }
}