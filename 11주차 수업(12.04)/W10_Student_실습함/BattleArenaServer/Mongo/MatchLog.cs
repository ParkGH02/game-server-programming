using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  [10주차] 판 로그 문서 — MongoDB 에 이 모양 그대로 들어갑니다
    ///
    ///  {
    ///    "_id"       : ObjectId("…"),            ← MongoDB 가 자동으로 붙이는 번호
    ///    "match_id"  : 7,                         ← MySQL matches.id (두 DB 를 잇는 고리)
    ///    "round_no"  : 3,
    ///    "started_at": ISODate("…"), "ended_at": ISODate("…"),
    ///    "players"   : [ { "db_id": 1, "nickname": "홍길동", "score": 23, "ranking": 1, … }, … ],
    ///    "events"    : [ { "t": 3.2, "type": "pickup", "who": "홍길동", "item": "gem", "points": 5, "x": 120, "y": 80 },
    ///                    { "t": 3.2, "type": "lead",   "who": "홍길동", "score": 5 }, … ]
    ///  }
    ///
    ///  ★ 7주차 정규화라면 players · events 를 테이블로 쪼갰을 겁니다.
    ///    MongoDB 는 한 판에 딸린 것을 문서 하나에 "품습니다"(임베드).
    ///    판 로그는 판 단위로 통째로 쓰고 통째로 읽으니까 이게 편합니다.
    ///
    ///  ★ [BsonElement("이름")] : C# 속성 이름 ↔ 문서 칸 이름
    ///    [BsonIgnoreIfNull]    : null 이면 칸 자체를 안 넣음 → 사건마다 모양이 다름
    ///    [BsonIgnoreExtraElements] : 문서에 C# 에 없는 칸이 있어도 에러 내지 말 것
    ///                                (없으면 FormatException — 실제로 확인)
    /// ═══════════════════════════════════════════════
    /// </summary>
    [BsonIgnoreExtraElements]
    public class MatchLog
    {
        [BsonId]                     public ObjectId        Id        { get; set; }
        [BsonElement("match_id")]    public long            MatchId   { get; set; }
        [BsonElement("round_no")]    public int             RoundNo   { get; set; }
        [BsonElement("started_at")]  public DateTime        StartedAt { get; set; }
        [BsonElement("ended_at")]    public DateTime        EndedAt   { get; set; }
        [BsonElement("players")]     public List<LogPlayer> Players   { get; set; } = new List<LogPlayer>();
        [BsonElement("events")]      public List<LogEvent>  Events    { get; set; } = new List<LogEvent>();

        /// <summary>저장 큐의 MatchRecord + MySQL 판 번호 → 판 로그 문서 (완성본)</summary>
        public static MatchLog From(MatchRecord m, long matchId) => new MatchLog
        {
            MatchId   = matchId,
            RoundNo   = m.RoundNo,
            StartedAt = m.StartedAt.ToUniversalTime(),
            EndedAt   = m.EndedAt.ToUniversalTime(),
            Players   = m.Entries.Select(e => new LogPlayer
            {
                DbId = e.PlayerId, Nickname = e.Nickname, Score = e.Score,
                Ranking = e.Ranking, Coins = e.Coins, Gems = e.Gems,
            }).ToList(),
            Events    = m.Events.Select(e => new LogEvent
            {
                T = e.T, Type = e.Type, Who = e.Who,
                Item = e.Item, Points = e.Points, X = e.X, Y = e.Y, Score = e.Score,
            }).ToList(),
        };
    }

    [BsonIgnoreExtraElements]
    public class LogPlayer
    {
        [BsonElement("db_id")]    public int    DbId     { get; set; }
        [BsonElement("nickname")] public string Nickname { get; set; } = "";
        [BsonElement("score")]    public int    Score    { get; set; }
        [BsonElement("ranking")]  public int    Ranking  { get; set; }
        [BsonElement("coins")]    public int    Coins    { get; set; }
        [BsonElement("gems")]     public int    Gems     { get; set; }
    }

    [BsonIgnoreExtraElements]
    public class LogEvent
    {
        [BsonElement("t")]      public double  T      { get; set; }
        [BsonElement("type")]   public string  Type   { get; set; } = "";
        [BsonElement("who")]    public string  Who    { get; set; } = "";
        [BsonElement("item"),   BsonIgnoreIfNull] public string? Item   { get; set; }
        [BsonElement("points"), BsonIgnoreIfNull] public int?    Points { get; set; }
        [BsonElement("x"),      BsonIgnoreIfNull] public int?    X      { get; set; }
        [BsonElement("y"),      BsonIgnoreIfNull] public int?    Y      { get; set; }
        [BsonElement("score"),  BsonIgnoreIfNull] public int?    Score  { get; set; }
    }
}
