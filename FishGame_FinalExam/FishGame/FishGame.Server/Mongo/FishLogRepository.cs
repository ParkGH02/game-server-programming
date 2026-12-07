using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MongoDB.Driver;

namespace FishGame.Server
{
    // 판 로그 저장, 조회 (SQL은 PlayerRepository 등에, MongoDB는 여기에)
    // 필터는 Builders + 람다로 만듦 (칸 이름, 값을 문자열로 조립하지 않음 -> 인젝션 방지, 칸 이름 틀리면 컴파일 때 잡힘)
    public static class FishLogRepository
    {
        // 판 로그 하나 넣기 (SQL INSERT 자리). 넣으면 log.Id에 _id가 채워짐
        // 같은 gid를 또 넣으면 MongoWriteException (DuplicateKey, 11000). 잡는 건 부르는 쪽
        public static async Task InsertAsync(FishLog log)
        {
            await MongoStore.Logs.InsertOneAsync(log);
        }

        // 이 닉네임이 나온 최근 판 count개 (최신순, 없으면 빈 List)
        // ElemMatch : players 배열 안에서 조건(p.Nickname == nickname)에 맞는 칸이 하나라도 있으면 그 문서
        //   -> { players: { $elemMatch: { nickname: "물고기1" } } }
        // 인덱스 ix_player_recent(players.nickname, ended_at 내림차순)로 바로 찾음
        public static async Task<List<FishLog>> RecentByNicknameAsync(string nickname, int count)
        {
            FilterDefinition<FishLog> filter = Builders<FishLog>.Filter.ElemMatch(x => x.Players, p => p.Nickname == nickname);

            return await MongoStore.Logs.Find(filter)
                                        .SortByDescending(x => x.EndedAt)
                                        .Limit(count)
                                        .ToListAsync();
        }

        // 판 번호로 하나 (없으면 null). 인덱스 uq_gid
        public static async Task<FishLog?> FindByGidAsync(int gid)
        {
            return await MongoStore.Logs.Find(x => x.Gid == gid).FirstOrDefaultAsync();
        }
    }
}
