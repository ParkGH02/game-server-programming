using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace FishGame.Server
{
    // 접속 중 목록, 누가 어느 방에 있나 (Redis)
    //   SET  fish:online  닉네임들 (로그인 + 닉네임 있는 사람)
    //   HASH fish:where   닉네임 -> 방 번호 (방에 있을 때만)
    //
    //   Redis 명령                     C#
    //   SADD fish:online 닉네임        SetAdd
    //   SREM fish:online 닉네임        SetRemove
    //   SMEMBERS fish:online           SetMembersAsync
    //   HSET fish:where 닉네임 방      HashSet
    //   HDEL fish:where 닉네임         HashDelete
    //   HGETALL fish:where             HashGetAllAsync
    //
    // 원본은 서버 메모리(세션 목록, session.Room). 서버가 한 대라 난입 판단은 메모리로 함 (Matchmaker lock 안)
    // Redis는 사본: 서버가 여러 대가 되면 다른 서버도 "누가 어디 있나"를 여기서 봄. 지금은 O 키 목록, 서버 명령 who
    //
    // 쓰기는 FireAndForget: 보내기만 하고 답을 안 기다림
    //   로그인, 방 입장/퇴장, 판 끝은 Matchmaker lock 안이나 틱에서 불림 -> 여기서 기다리면 판이 멈춤
    //   실패해도 게임은 그대로. 서버 시작, Redis 다시 연결 때 메모리로 다시 채워서 맞춤
    public static class PresenceCache
    {
        public const string ONLINE_KEY = "fish:online";
        public const string WHERE_KEY = "fish:where";

        // 접속 중 한 사람 (RoomId 0 = 대기실)
        public class Entry
        {
            public string Nickname { get; set; } = "";
            public int RoomId { get; set; }
        }

        // 로그인(닉네임 있음), 닉네임 정함
        public static void SetOnline(string nickname)
        {
            Write(nickname, db => db.SetAdd(ONLINE_KEY, nickname, CommandFlags.FireAndForget));
        }

        // 나감: 목록과 방 둘 다 빼기
        public static void SetOffline(string nickname)
        {
            Write(nickname, db =>
            {
                db.SetRemove(ONLINE_KEY, nickname, CommandFlags.FireAndForget);
                db.HashDelete(WHERE_KEY, nickname, CommandFlags.FireAndForget);
            });
        }

        // 방에 들어감 (처음 모임, 매칭, 난입)
        public static void SetRoom(string nickname, int roomId)
        {
            Write(nickname, db => db.HashSet(WHERE_KEY, nickname, roomId, When.Always, CommandFlags.FireAndForget));
        }

        // 방에서 나옴 (퇴장, 판 끝)
        public static void ClearRoom(string nickname)
        {
            Write(nickname, db => db.HashDelete(WHERE_KEY, nickname, CommandFlags.FireAndForget));
        }

        // 쓰기 공통: 닉네임 없거나 Redis 끊겼으면 건너뜀, 예외는 여기서 다 잡음 (부르는 쪽은 lock 안, 틱)
        private static void Write(string nickname, Action<IDatabase> write)
        {
            if (nickname.Length == 0 || !RedisStore.IsAvailable) return;

            try
            {
                write(RedisStore.Db0);
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[접속표] Redis 쓰기 실패 ({ex.GetType().Name}) : 게임은 그대로");
                Console.ResetColor();
            }
        }

        // 접속 중 목록 읽기 (닉네임 순)
        public static async Task<List<Entry>> ListAsync()
        {
            IDatabase db = RedisStore.Db0;   // 두 번 부르니 받아 둠

            RedisValue[] names = await db.SetMembersAsync(ONLINE_KEY);
            HashEntry[] rooms = await db.HashGetAllAsync(WHERE_KEY);

            // 닉네임 -> 방 번호
            var roomOf = new Dictionary<string, int>();
            foreach (HashEntry h in rooms)
            {
                roomOf[h.Name.ToString()] = (int)h.Value;
            }

            return names.Select(n => n.ToString())
                        .OrderBy(n => n, StringComparer.Ordinal)
                        .Select(n => new Entry { Nickname = n, RoomId = roomOf.TryGetValue(n, out int r) ? r : 0 })
                        .ToList();
        }

        // 서버 시작, Redis 다시 연결 때: 메모리(원본)로 덮어쓰기
        // 시작 때는 지난번 서버가 꺼지면서 못 지운 사람이 남아 있을 수 있어서 지우고 시작
        public static async Task SyncAsync(string why)
        {
            if (!RedisStore.IsAvailable) return;

            try
            {
                List<Entry> now = GameServer.Instance.OnlineList();
                IDatabase db = RedisStore.Db0;

                // 1. 지우기
                await db.KeyDeleteAsync(new RedisKey[] { ONLINE_KEY, WHERE_KEY });

                // 2. 한 번에 넣기 (SADD 키 닉 닉 ... / HSET 키 닉 방 닉 방 ...)
                if (now.Count > 0)
                {
                    await db.SetAddAsync(ONLINE_KEY, now.Select(e => (RedisValue)e.Nickname).ToArray());
                }

                HashEntry[] rooms = now.Where(e => e.RoomId > 0)
                                       .Select(e => new HashEntry(e.Nickname, e.RoomId))
                                       .ToArray();
                if (rooms.Length > 0)
                {
                    await db.HashSetAsync(WHERE_KEY, rooms);
                }

                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"[접속표] 메모리 -> Redis {now.Count}명 채움 ({why})");
                Console.ResetColor();
            }
            catch (Exception ex) when (ex is RedisException || ex is TimeoutException)
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine($"[접속표] 다시 채우기 실패 ({ex.GetType().Name}) : 게임은 그대로");
                Console.ResetColor();
            }
        }
    }
}
