using System;
using System.Collections.Generic;
using System.Linq;

namespace FishGame.Server
{
    // 매칭 담당 (서버에 하나)
    // 흐름: M 요청 -> 자리 남은 방 있으면 그 방으로 -> 없으면 대기열 -> MIN_PLAYERS 모이면 새 방
    // 난입: 닉네임으로 친구를 찾아 그 방으로 (DropIn)
    // 방이 없어지는 경우: 다 나가서 빈 방 (Remove) / 판 끝 (EndRoom)
    // 대기열과 방 목록은 여러 세션이 동시에 건드려서 lock으로 감쌈
    public class Matchmaker
    {
        public const int MIN_PLAYERS = 2;

        private readonly object _lock = new();
        private readonly List<ClientSession> _waiting = new();
        private readonly Dictionary<int, Room> _rooms = new();
        private int _nextRoomId = 0;

        // 통계용
        public int RoomCount
        {
            get { lock (_lock) return _rooms.Count; }
        }

        public int WaitingCount
        {
            get { lock (_lock) return _waiting.Count; }
        }

        // 매칭 기다리는 중인지 (오래 가만히 있는 접속 정리에서 씀. 기다리는 사람은 안 끊음)
        public bool IsWaiting(ClientSession session)
        {
            lock (_lock) return _waiting.Contains(session);
        }

        public void Request(ClientSession session)
        {
            lock (_lock)
            {
                // 이미 끊긴 세션이면 무시 (끊긴 뒤에 방에 들어가는 것 방지)
                if (session.IsClosed) return;

                // 1. 이미 대기 중이거나 방에 있으면 거절
                if (_waiting.Contains(session) || session.Room != null)
                {
                    _ = session.SendAsync(new ResponsePacket
                    {
                        Type = PacketType.MATCH_RES,
                        Result = false,
                        Code = ResultCode.AlreadyMatching,
                    });
                    return;
                }

                _ = session.SendAsync(new ResponsePacket
                {
                    Type = PacketType.MATCH_RES,
                    Result = true,
                    Code = ResultCode.Ok,
                });

                // 2. 자리 남은 방이 있으면 그 방으로
                Room? open = _rooms.Values.FirstOrDefault(r => !r.IsFull);
                if (open != null)
                {
                    open.Join(session);
                    return;
                }

                // 3. 없으면 대기열에 넣고, 다 모이면 새 방
                _waiting.Add(session);
                Console.WriteLine($"[매칭] {session.Nickname} 대기 | 대기 {_waiting.Count}명");

                if (_waiting.Count >= MIN_PLAYERS)
                {
                    CreateRoom();
                }
            }
        }

        // 난입: 닉네임으로 친구를 찾아 그 방으로
        // 확인 순서: 나(대기, 방) -> 친구 접속 -> 친구가 방에 있나 -> 방 자리
        public void DropIn(ClientSession session, string targetNickname)
        {
            lock (_lock)
            {
                if (session.IsClosed) return;

                // 1. 나는 이미 대기 중이거나 방에 있으면 안 됨
                if (_waiting.Contains(session) || session.Room != null)
                {
                    SendDropInRes(session, ResultCode.AlreadyMatching, targetNickname);
                    return;
                }

                // 2. 친구가 접속해 있나
                ClientSession? target = GameServer.Instance.FindByNickname(targetNickname.Trim());
                if (target == null)
                {
                    SendDropInRes(session, ResultCode.TargetOffline, targetNickname);
                    return;
                }

                // 3. 친구가 진행 중인 방에 있나 (끝난 방은 목록에서 빠져 있음)
                Room? room = target.Room;
                if (room == null || !_rooms.ContainsKey(room.Id))
                {
                    SendDropInRes(session, ResultCode.TargetNotInGame, targetNickname);
                    return;
                }

                // 4. 자리가 있나
                if (room.IsFull)
                {
                    SendDropInRes(session, ResultCode.RoomFull, targetNickname);
                    return;
                }

                // 5. 통과 -> 응답 먼저, 그다음 방에 넣기 (MATCHED, GAME_START는 Join이 보냄)
                SendDropInRes(session, ResultCode.Ok, targetNickname);
                room.Join(session);

                Console.WriteLine($"[난입] {session.Nickname} -> {target.Nickname}의 {room.Id}번 방");
            }
        }

        // 끊긴 사람 정리: 대기열이나 방에서 빼기
        public void Remove(ClientSession session)
        {
            lock (_lock)
            {
                if (_waiting.Remove(session))
                {
                    Console.WriteLine($"[매칭] {session.Nickname} 대기 취소 | 대기 {_waiting.Count}명");
                    return;
                }

                Room? room = session.Room;
                if (room == null) return;

                room.Leave(session);

                if (room.Count == 0)
                {
                    room.Close();
                    _rooms.Remove(room.Id);
                    Console.WriteLine($"[방] {room.Id}번 방 삭제 (빈 방) | 방 {_rooms.Count}개");
                }
            }
        }

        // 판 끝 (GameLoop가 부름): 방 목록에서 빼고 -> 결과 보내고 비우기
        public void EndRoom(Room room, EndReason reason)
        {
            lock (_lock)
            {
                // 그사이 다 나가서 이미 지워진 방이면 할 일 없음
                if (!_rooms.Remove(room.Id)) return;

                room.End(reason);
                Console.WriteLine($"[방] {room.Id}번 방 닫음 | 방 {_rooms.Count}개");
            }
        }

        // 서버 종료: 진행 중인 판 전부 끝내 달라고 부탁 (각 방 틱 스레드가 다음 틱에 끝냄) -> 방 수
        public int EndAll()
        {
            lock (_lock)
            {
                foreach (Room room in _rooms.Values)
                {
                    room.Loop.RequestEnd();
                }

                return _rooms.Count;
            }
        }

        // 대기열 전원으로 새 방 만들기 (lock 안에서만 부름)
        private void CreateRoom()
        {
            var members = new List<ClientSession>(_waiting);
            _waiting.Clear();

            _nextRoomId++;
            var room = new Room(_nextRoomId);
            _rooms[room.Id] = room;

            room.AddFirstMembers(members);
        }

        // 난입 응답 (실패면 서버 로그도)
        private void SendDropInRes(ClientSession session, ResultCode code, string targetNickname)
        {
            _ = session.SendAsync(new ResponsePacket
            {
                Type = PacketType.DROP_IN_RES,
                Result = code == ResultCode.Ok,
                Code = code,
            });

            if (code != ResultCode.Ok)
            {
                Console.WriteLine($"[난입] {session.Nickname} -> {targetNickname} 실패 : {code}");
            }
        }
    }
}