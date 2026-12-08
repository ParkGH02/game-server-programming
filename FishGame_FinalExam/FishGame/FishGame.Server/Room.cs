using System;
using System.Collections.Generic;
using System.Linq;

namespace FishGame.Server
{
    // 방 1개
    // 하는 일: 사람 넣기, 빼기 -> 방 사람들에게 알리기 -> 판 끝나면 결과 보내고 저장 요청하고 비우기
    // 사람 목록은 Matchmaker의 lock 안에서만 바뀜. 판 안 위치, 점수는 GameLoop가 따로 가짐
    public class Room
    {
        public const int MAX_PLAYERS = 10;
        public const int BOARD_SIZE = 5;   // 끝날 때 보여 줄 등수

        public int Id { get; }
        public GameLoop Loop { get; }

        private readonly List<ClientSession> _members = new();

        public int Count => _members.Count;
        public bool IsFull => _members.Count >= MAX_PLAYERS;

        public Room(int id)
        {
            Id = id;
            Loop = new GameLoop(this);
        }

        // 새 방에 처음 모인 사람들: 다 넣고 -> MATCHED -> GAME_START -> 틱 시작
        public void AddFirstMembers(List<ClientSession> sessions)
        {
            foreach (ClientSession s in sessions)
            {
                _members.Add(s);
                s.Room = this;
                Loop.AddPlayer(s);
                PresenceCache.SetRoom(s.Nickname, Id);   // Redis 접속표 (기다리지 않음)
            }

            Broadcast(MakeMatched());
            Broadcast(Loop.MakeStartPacket());
            Loop.Start();

            Console.WriteLine($"[방] {Id}번 방 생성 : {MemberNames()} | {Count}명");
        }

        // 나중에 들어온 사람: 원래 있던 사람들에게 ROOM_JOIN -> 넣고 -> 본인에게 MATCHED, GAME_START
        public void Join(ClientSession session)
        {
            Broadcast(new RoomMemberPacket
            {
                Type = PacketType.ROOM_JOIN,
                PlayerId = session.Id,
                Nickname = session.Nickname,
            });

            _members.Add(session);
            session.Room = this;
            Loop.AddPlayer(session);
            PresenceCache.SetRoom(session.Nickname, Id);

            _ = session.SendAsync(MakeMatched());
            _ = session.SendAsync(Loop.MakeStartPacket());

            Console.WriteLine($"[방] {Id}번 방 입장 : {session.Nickname} | {Count}명");
        }

        // 나감: 빼고 -> 남은 사람들에게 ROOM_LEAVE
        public void Leave(ClientSession session)
        {
            if (!_members.Remove(session)) return;
            session.Room = null;
            Loop.RemovePlayer(session);
            PresenceCache.ClearRoom(session.Nickname);

            Broadcast(new RoomMemberPacket
            {
                Type = PacketType.ROOM_LEAVE,
                PlayerId = session.Id,
                Nickname = session.Nickname,
            });

            Console.WriteLine($"[방] {Id}번 방 퇴장 : {session.Nickname} | {Count}명");
        }

        // 빈 방 정리: 틱만 멈춤
        public void Close()
        {
            Loop.Stop();
        }

        // 판 끝: 점수 순위 -> GAME_END -> 결과 저장 요청 -> 모두 방에서 빼기 (다시 M 가능)
        // EndRoom을 거쳐 틱 스레드에서 불림 -> GameLoop 점수를 바로 읽어도 됨
        public void End(EndReason reason)
        {
            Loop.Stop();

            // 1. 점수 높은 순
            List<Player> ranked = Loop.GetRanking();

            // 2. 1~5등 표 "순위,닉네임,점수|..."
            var lines = new List<string>();
            for (int i = 0; i < ranked.Count && i < BOARD_SIZE; i++)
            {
                lines.Add($"{i + 1},{ranked[i].Session.Nickname},{ranked[i].Score}");
            }

            string winner = ranked.Count > 0 ? ranked[0].Session.Nickname : "";
            int winnerScore = ranked.Count > 0 ? ranked[0].Score : 0;

            Broadcast(new GameEndPacket
            {
                Reason = reason,
                Winner = winner,
                Score = winnerScore,
                Board = string.Join("|", lines),
            });

            // 3. 결과 저장 요청 (큐에 넣기만, DB 저장은 SaveQueue 작업자가)
            // 대기 3초 중에 끝난 판(서버 종료)은 한 게 없어서 저장 안 함
            if (ranked.Count > 0 && Loop.HasStarted)
            {
                GameServer.Instance.Saves.Enqueue(MakeRecord(reason, ranked));
            }

            // 4. 모두 빼기
            foreach (ClientSession s in _members)
            {
                s.Room = null;
                PresenceCache.ClearRoom(s.Nickname);
            }
            _members.Clear();

            Console.WriteLine($"[판] {Id}번 방 끝 ({reason}) | 1등 {winner} {winnerScore}점");
        }

        // 방 사람 전체에게 보내기
        // 보내다가 끊기면 목록이 바뀔 수 있어서 복사본으로 돎
        public void Broadcast(object packet)
        {
            foreach (ClientSession s in _members.ToList())
            {
                _ = s.SendAsync(packet);
            }
        }

        // 판 결과 -> 저장할 기록 (등수는 ranked 순서 그대로, 끝까지 남은 사람만, 판 안 사건 포함)
        private GameRecord MakeRecord(EndReason reason, List<Player> ranked)
        {
            var record = new GameRecord
            {
                RoomId = Id,
                StartedAt = Loop.StartedAt,
                EndedAt = DateTime.Now,
                Reason = reason,
                Events = Loop.Events,
            };

            for (int i = 0; i < ranked.Count; i++)
            {
                Player p = ranked[i];

                record.Entries.Add(new GameEntry
                {
                    DbId = p.Session.DbId,
                    Nickname = p.Session.Nickname,
                    FinalScore = p.Score,
                    Ranking = i + 1,
                    Kills = p.Kills,
                    Deaths = p.Deaths,
                    ItemsEaten = p.ItemsEaten,
                    BestScore = p.BestScore,
                });
            }

            return record;
        }

        private MatchedPacket MakeMatched()
        {
            return new MatchedPacket
            {
                RoomId = Id,
                Members = string.Join("|", _members.Select(m => $"{m.Id},{m.Nickname}")),
            };
        }

        private string MemberNames()
        {
            return string.Join(", ", _members.Select(m => m.Nickname));
        }
    }
}