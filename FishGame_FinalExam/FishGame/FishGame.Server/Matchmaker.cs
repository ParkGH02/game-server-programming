using System;
using System.Collections.Generic;
using System.Linq;

namespace FishGame.Server
{
    // 매칭 담당 (서버에 하나)
    // 흐름: M 요청 -> 자리 남은 방 있으면 그 방으로 -> 없으면 대기열 -> MIN_PLAYERS 모이면 새 방
    // 방이 없어지는 경우: 다 나가서 빈 방 (Remove) / 판 끝 (EndRoom)
    // 대기열과 방 목록은 여러 세션이 동시에 건드려서 lock으로 감쌈
    public class Matchmaker
    {
        public const int MIN_PLAYERS = 2;

        private readonly object _lock = new();
        private readonly List<ClientSession> _waiting = new();
        private readonly Dictionary<int, Room> _rooms = new();
        private int _nextRoomId = 0;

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
    }
}