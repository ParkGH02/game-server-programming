# 10주차 실습 — TICKET-061 판 기록이 남는다

판 안에서 일어난 일(아이템 줍기 · 선두 바뀜)을 **MongoDB 판 로그**로 남깁니다.
이 폴더의 8 · 9주차 부분(MySQL 저장 · Redis 랭킹)은 완성본입니다.

## 준비

1. MongoDB Community Server 를 설치합니다 (서비스로 포트 27017 에서 켜짐) + MongoDB Compass
2. `BattleArenaServer/dbsettings.sample.json` 을 복사해 `dbsettings.json` 으로 만들고 비밀번호 칸 채우기
   (`"Mongo": "mongodb://127.0.0.1:27017/?serverSelectionTimeoutMS=3000"` 줄도 있어야 합니다)
3. `BattleArena.sln` 열기 → NuGet 복원
4. **MongoLab**(예제 M) 실행 → 1번에서 `{ "ok" : 1.0 }`

## 할 일 — TODO 6개

| # | 파일 | 내용 | 막히면 |
|---|---|---|---|
| 1 | `Mongo/MongoStore.cs` | MongoDB 연결 · ping | 예제 M 1번 |
| 2 | `Mongo/MatchLogRepository.cs` | 판 로그 넣기 (`InsertOneAsync`) | 예제 M 2번 |
| 3 | 〃 | 이 닉네임의 최근 판 n개 (`players.nickname`) | 예제 M 4번 · 5번 |
| 4 | 〃 | 판 번호로 찾기 (없으면 null) | 예제 M 4번 |
| 5 | `Db/SaveQueue.cs` | MySQL 저장 뒤 판 로그 저장 | 주석 |
| 6 | `ClientSession.cs` | 로그인 인사에 지난 판 기록 | TODO 3 |

순서 : 1 → 2 → 5 → 3 · 4 → 6. 비워 둔 상태로도 빌드 · 실행됩니다 (판 로그만 안 남음).

## 확인

- 판이 끝나면 서버 로그에 `[로그] N판 → MongoDB (사건 N개 · _id …)`
- 서버 창 `log 내닉네임` · `replay 판번호`
- Compass 에서 battlearena → match_logs 문서 보기
- 다시 접속하면 인사에 `· 지난 판 N위 (N점 · 보석 N개)`

## 제출

eClass 에 스크린샷, 코드는 GitHub 에 커밋 (`dbsettings.json` 은 올라가지 않는 게 정상).
