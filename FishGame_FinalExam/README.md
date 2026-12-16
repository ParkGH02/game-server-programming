# README

# FishGame 서버 (게임서버프로그래밍 기말 프로젝트)

물고기가 아이템을 먹고 커져서 다른 물고기를 잡아먹는 온라인 게임의 서버와 콘솔 클라이언트입니다.

- 21210252 박건호 / 기획은 1조, 서버와 클라이언트 구현은 개인
- GitHub : [https://github.com/ParkGH02/game-server-programming](https://github.com/ParkGH02/game-server-programming) (이 폴더 : `FishGame_FinalExam/`)
- 서버 : C# .NET 8 콘솔, TCP 7777(로그인, 매칭, 판 사건) + UDP 7778(이동, 위치)
- DB : **MySQL**(계정, 판 결과, 전적) + **Redis**(랭킹, 접속 중 목록, 로그인 잠금) + **MongoDB**(판 로그)
- 세 DB 중 무엇이 꺼져도 서버는 켜지고 게임은 계속됩니다 (아래 “DB가 꺼졌을 때”)
- 수업 때 만든 배틀아레나 서버 구조(GameServer, ClientSession, PacketHelper, UdpServer, GameLoop, SaveQueue, RankingCache)를 바탕으로, 방 여러 개(Matchmaker, Room, 방마다 GameLoop)와 물고기 게임 규칙을 더해서 키웠습니다
- 서버 구조(클래스, 함수 구성과 흐름)와 구현 순서, 게임 규칙은 제가 정했고, 코드는 그 설계대로 Claude(AI)가 수정 및 작성했습니다. AI 사용 기록은 `prompts.md`에 있습니다

## 1. 실행 방법 (교수님 PC 기준)

### 준비물

| 무엇 | 버전, 주소 |
| --- | --- |
| Visual Studio | **Visual Studio 2022 17.14 이상 또는 Visual Studio 2026** (솔루션이 새 형식 `.slnx`라서). 그보다 낮으면 `dotnet build FishGame.slnx` (.NET SDK 9.0.200 이상) |
| .NET | .NET 8 |
| MySQL | 8.x, `localhost:3306` |
| Redis | `127.0.0.1:6379` (수업과 같은 Windows용 Redis) |
| MongoDB | `127.0.0.1:27017` |

### 순서

1. **세 DB 켜기** : MySQL, Redis, MongoDB 서비스가 실행 중인지 확인 (Win + R -> `services.msc`)
2. **MySQL DB 만들기** : MySQL Workbench에 root로 접속 -> `FishGame/Database/00_setup.sql`을 열어서 전체 실행
    - 만드는 것 : DB `fishgame`, 테이블 3개(`players`, `games`, `game_records`), 서버 전용 계정 `fish_server`
    - 주의 : 이미 `fishgame` DB나 `fish_server` 계정이 있으면 지우고 새로 만듭니다
3. **DB 접속 설정 확인** : `FishGame/FishGame.Server/dbsettings.json`
    - **제출 zip** : 이 파일이 들어 있고, `00_setup.sql`과 같은 제출용 비밀번호, 포트 3306으로 맞춰 두었습니다. 고칠 것 없음 (MySQL 포트가 3306이 아니면 `Port=`만 고치기)
    - **GitHub에서 받은 경우** : 비밀번호가 든 파일은 올리지 않았습니다. `dbsettings.sample.json`을 복사해서 `dbsettings.json`으로 만들고, `00_setup.sql`의 `IDENTIFIED BY '비밀번호'`와 같은 비밀번호를 적기
    
    ```json
    {
      "ConnectionString": "Server=127.0.0.1;Port=3306;Database=fishgame;User ID=fish_server;Password=비밀번호;Connection Timeout=3;",
      "Mongo": "mongodb://127.0.0.1:27017/?serverSelectionTimeoutMS=3000",
      "Redis": "127.0.0.1:6379"
    }
    ```
    
4. **빌드** : `FishGame/FishGame.slnx`를 Visual Studio로 열고 빌드 (Ctrl + Shift + B). NuGet 패키지는 자동으로 받아짐
    - MySqlConnector 2.4.0, MongoDB.Driver 3.14.1, StackExchange.Redis 2.13.23, Newtonsoft.Json 13.0.4
5. **서버 실행** : `FishGame.Server`를 시작 프로젝트로 실행 (또는 `FishGame.Server/bin/Debug/net8.0/FishGame.Server.exe`). 아래 초록 줄이 나오면 준비 끝
    
    ```
    [DB] 연결 성공 : MySQL 8.x
    [Mongo] 연결 성공 : fishgame (판 로그 0개)
    [Redis] 연결 성공 : 127.0.0.1:6379
    [랭킹] MySQL -> Redis 0명 채움 (서버 시작)
    [UDP] 포트 7778 대기 중...
    [TCP] 포트 7777 대기 중...
    ```
    
6. **클라이언트 2개 실행** : `FishGame.TestClient/bin/Debug/net8.0/FishGame.TestClient.exe`를 두 번 더블클릭
    - 창이 세로 34줄, 가로 44칸보다 작으면 맵을 숨기고 로그만 보여 줍니다 (창을 키우거나 Ctrl + 마우스 휠로 글씨를 줄이기)
7. **플레이** : 각 창에서
    1. 아이디(영어, 숫자, `_` 4~20자), 비밀번호 입력 (비밀번호는 `*`로 보임)
    2. **R** 가입 -> **L** 로그인 -> **N** 닉네임(한글, 영어, 숫자, `_` 2~12자) 정하기
    3. 두 창 모두 **M** 매칭 -> 3초 뒤 판 시작 -> **WASD**로 이동
    4. 판이 끝나면 **H** 내 전적, **T** 랭킹

### 서버 실행 인자 (테스트용)

`FishGame.Server/Properties/launchSettings.json`의 `commandLineArgs` 또는 명령 창에서 줍니다. 아무것도 안 주면 판 180초, 목표 300점입니다.

| 인자 | 하는 일 |
| --- | --- |
| `--round 60 --goal 50` | 판 60초, 목표 50점 |
| `--public` | 다른 PC에서도 접속 받기 (기본은 이 PC `127.0.0.1`만) |

## 2. 강의에서 배운 내용을 쓴 곳

| No. | 배운 내용 | FishGame에서 | 파일 |
| --- | --- | --- | --- |
| 1 | TCP 서버, 길이 머리말 패킷, async 다중 접속 | `[본문 길이 4바이트][JSON]`. 길이만큼 다 받을 때까지 반복해서 받음(TCP는 경계가 없어서). 65535 넘거나 0 이하면 끊음. 접속마다 `RunAsync` 하나 (스레드를 따로 안 만듦). 로그인, 가입, 매칭, 난입, 판 시작/끝, 아이템, 잡아먹기, 부활, 전적, 랭킹 | `PacketHelper.cs`, `GameServer.cs`, `ClientSession.cs`, `Packets.cs` |
| 2 | UDP 위치 동기화 | 이동 입력 `MOVE|id|seq|dx|dy`, 틱마다 전체 위치 `STATE|AckSeq|id,x,y,점수|...`와 아이템 `ITEMS` (초당 30번). 하나 빠져도 다음 STATE가 덮음 | `UdpServer.cs`, `GameLoop.SendState`, 클라 `Program.cs` |
| 2 | 보간 | **안 함.** 맵이 콘솔 글자 칸이라 칸과 칸 사이를 그릴 수 없어서 효과가 작다고 판단 |  |
| 3 | 서버 권위, 틱 루프, 치팅 방어 | 클라는 방향만 보내고 위치, 아이템, 점수, 잡아먹기(30% 덮기), 부활은 서버 틱(33ms)이 계산. 입력 검사 : TCP 접속 IP와 같은지, HELLO로 등록한 주소인지, 한 칸 이내인지, 이미 처리한 번호인지, 사람마다 입력 큐 5개까지, 걸음 쿨타임(3틱) | `GameLoop.cs`, `UdpServer.cs`, `Player.cs` |
| 3 | 클라 예측 | 키를 누르면 내 화면에서 먼저 한 칸 움직이고, STATE의 `AckSeq`(서버가 처리한 내 입력 번호)로 보정 : 처리된 입력은 버리고 남은 입력만 서버 위치에 다시 적용. 테스트용 키 **P**(예측 켜기/끄기), **G**(이동을 200ms 늦게 보내는 가짜 지연) | 클라 `Program.cs` (`TryMove`, `HandleState`, `Reconcile`) |
| 4 | MySQL 설계, C# 연동, 트랜잭션, 저장 큐 | 테이블 3개(아래 3장). 모든 SQL은 `@파라미터`. 판 저장은 트랜잭션 하나(`games` -> `game_records` -> `players` 누적). 틱은 저장 큐(Channel)에 넣기만 하고 작업자 하나가 저장, 3번 재시도, 그래도 실패하면 파일에 남겼다가 다시 넣음 | `Database/00_setup.sql`, `Db/*.cs` (`GameRepository`, `SaveQueue`, `PlayerRepository`, `HistoryRepository`, `RankingRepository`) |
| 5 | Redis 랭킹(Sorted Set), 캐시 | `fish:rank:best` ZSET으로 TOP 10, 내 순위(ZREVRANK). 원본은 MySQL, Redis가 꺼지면 MySQL에서 읽고 다시 켜지면 MySQL로 다시 채움. 그 밖에 접속 중 목록(SET, HASH), 중복 로그인 잠금(SET NX EX), 로그인 실패 횟수(INCR + EXPIRE) | `Cache/RankingCache.cs`, `PresenceCache.cs`, `LoginLock.cs`, `LoginLimit.cs`, `RedisStore.cs` |
| 6 | MongoDB 판 로그, 다시 보기 | 판 하나 = 문서 하나(`fish_logs`), 사건(아이템, 잡아먹기, 부활, 1등 바뀜, 난입, 나감, 치트 의심 입력)을 배열로. 서버 명령 `log 닉네임`, `replay 판번호`. 필터는 빌더 람다 | `Mongo/FishLog.cs`, `FishLogRepository.cs`, `MongoStore.cs`, `ServerConsole.cs` |

## 3. 스키마 정의 (기획 요소 -> DB)

팀 기획서의 전적 요소(킬, 데스, 먹은 아이템 수, 죽기 전 최대 점수)를 기준으로 스키마를 정하고, 그 스키마대로 DB를 만들었습니다 (`Database/00_setup.sql`).

### 기획 요소가 들어간 곳

| 기획 요소 | 판 하나 | 누적 | 그 밖 |
| --- | --- | --- | --- |
| 킬 | `game_records.kills` | `players.total_kills` | MongoDB 사건 `kill` |
| 데스 | `game_records.deaths` | `players.total_deaths` |  |
| 먹은 아이템 수 | `game_records.items_eaten` | `players.total_items` | MongoDB 사건 `item` |
| 죽기 전 최대 점수 | `game_records.best_score` | `players.best_score` | Redis `fish:rank:best` (랭킹) |
| 계정, 닉네임 |  | `players.login_id`, `password_hash`, `nickname` |  |
| 판 기록 | `games` (시작, 끝, 끝난 이유), `game_records.final_score`, `ranking` | `players.play_count` |  |

### MySQL (원본)

```mermaid
erDiagram
    players ||--o{ game_records : "player_id"
    games ||--o{ game_records : "gid"
    players {
        INT player_id PK
        VARCHAR login_id UK
        VARCHAR password_hash
        VARCHAR nickname UK "NULL = 아직 없음"
        INT best_score
        INT total_kills
        INT total_deaths
        INT total_items
        INT play_count
        DATETIME created_at
        DATETIME last_login_at
    }
    games {
        INT gid PK
        DATETIME started_at
        DATETIME ended_at
        TINYINT end_reason "0 TimeOver, 1 ScoreReached, 2 ServerStop"
    }
    game_records {
        INT gid PK, FK
        INT player_id PK, FK
        INT final_score
        INT ranking
        INT kills
        INT deaths
        INT items_eaten
        INT best_score
    }
```

- `players` = 사람의 지금 상태 (가입 때 INSERT, 판 끝날 때 누적 UPDATE)
- `games`, `game_records` = 기록 (INSERT만). PK `(gid, player_id)`로 같은 판 중복 기록을 DB가 막음
- 인덱스 : `players(best_score DESC, player_id)` 랭킹용, `game_records(player_id, gid)` 내 전적용
- 서버 계정 `fish_server`는 SELECT, INSERT, UPDATE 권한만 (DELETE, DROP 없음)

### MongoDB `fishgame.fish_logs` (판 1개 = 문서 1개)

```json
{
  "gid": 12, "room_id": 1, "started_at": "...", "ended_at": "...", "end_reason": "TimeOver",
  "players": [ { "db_id": 1, "nickname": "물고기1", "score": 220, "ranking": 1, "kills": 2, "deaths": 0, "items": 18 } ],
  "events":  [ { "t": 12.3, "type": "kill", "who": "물고기1", "target": "물고기2", "score": 150, "cover": 0.42 } ]
}
```

- `gid`로 MySQL `games`와 연결 (unique 인덱스), `players.nickname` + `ended_at` 인덱스로 `log 닉네임` 조회

### Redis

| 키 | 자료형 | 내용 | 원본 |
| --- | --- | --- | --- |
| `fish:rank:best` | ZSET | 닉네임 -> 최고 점수 | MySQL `players.best_score` |
| `fish:online`, `fish:where` | SET, HASH | 접속 중 닉네임, 닉네임 -> 방 번호 | 서버 메모리 |
| `fish:login:{DB 번호}` | STRING (NX EX 60, 20초마다 연장) | 중복 로그인 잠금 | 서버 메모리 |
| `fish:loginfail:{아이디}` | STRING (INCR + EXPIRE 300) | 로그인 실패 횟수 (5번이면 5분 막음) | 없음 (잃어도 됨) |

### 왜 그 DB인가

1. 잃어버리면 안 되고 다른 데이터와 맞아야 함 -> **MySQL** (계정, 판 결과, 누적. 트랜잭션, UNIQUE, FK)
2. 아주 자주 읽거나 순위, 잃어도 원본으로 다시 채울 수 있음 -> **Redis** (랭킹, 접속 중, 잠금)
3. 한 판 안의 사건, 사건마다 칸이 다름, 통째로 쓰고 통째로 읽음 -> **MongoDB** (판 로그)

판이 끝나면 저장 큐 작업자가 **MySQL -> MongoDB -> Redis** 순서로 저장합니다. 게임 틱은 큐에 넣기만 하고 DB를 기다리지 않습니다.

## 4. 클라이언트

```
+----------------------------------------+
|      *                    .            |
|   *            *         .1.     *     |   맵 (제자리에서 계속 다시 그림)
|        .                 .            |
|       .@.                         *   |
+----------------------------------------+
@ 물고기1 70점 (반지름 1) (8,4) | 가까운 아이템 가로 1 세로 0
1 물고기3 50점 (반지름 1) 무적
L로그인 R가입 I다시 N닉네임 | M매칭 J난입 H전적 T랭킹 O접속 | WASD이동 P예측 G지연 Q종료
[아이템] 나 먹음 -> 70점                    색깔 로그 (최근 줄만)
[잡아먹기] 나 -> 물고기3(1) (+30점)
```

| 표시 | 뜻 |
| --- | --- |
| `@` 초록 | 나 |
| `1` `2` `3` … 빨강 | 같은 방 다른 사람 (로그에서는 `닉네임(1)`) |
| `*` 노랑 | 아이템 |
| `.` | 덩치(먹을 수 있는 범위). 50점마다 넓어짐 |
| 이름표 `무적` 하늘색 | 부활 뒤 3초 무적 |

| 키 | 하는 일 |
| --- | --- |
| L / R / I | 로그인 / 가입 / 아이디, 비번 다시 입력 |
| N | 닉네임 정하기 (확인 -> 확정) |
| M / J | 매칭 / 친구 방에 난입 (닉네임 입력) |
| WASD | 이동 |
| H | 내 전적 (누적 + 최근 5판) |
| T | 전체 랭킹 TOP 10 + 내 순위 |
| O | 접속 중 목록 (대기실 / 몇 번 방) |
| P / G | 클라 예측 켜기, 끄기 / 가짜 지연 200ms 켜기, 끄기 (테스트용) |
| Q | 종료 |

## 5. 서버 창 명령

| 명령 | 하는 일 |
| --- | --- |
| `log 닉네임` | 그 사람이 나온 최근 판 5개 (MongoDB) |
| `replay 판번호` | 그 판에서 일어난 일을 시간 순서대로 (MongoDB) |
| `rank` | 랭킹 TOP 10을 Redis와 MySQL에서 각각 읽어서 비교 |
| `rebuild` | Redis 랭킹을 MySQL에서 다시 채우기 |
| `who` | 접속 중 목록을 Redis와 서버 메모리에서 각각 읽어서 비교 |
| `locks` | 로그인 잠금 (Redis 키 값, 남은 시간) |
| `stats` | `[통계]` 한 줄 : 접속, 로그인, 방, 매칭 대기, 저장 대기, 파일 대기, 틱 평균/최대, 서버가 끊은 접속 (30초마다 자동) |
| `quit` | 안전하게 끄기 (Ctrl + C도 같음) : 새 접속 막기 -> 진행 중인 판 끝내기(ServerStop) -> 저장 큐 비우기 -> 접속 끊기 |

## 6. 게임 규칙

- 맵 40 x 20, 아이템을 먹으면 +10점 (맵에 항상 15개)
- 50점마다 반지름 +1 (최대 5) -> 덩치가 크면 옆 칸 아이템도 먹음
- 점수가 높은 쪽이 상대 몸을 30% 이상 덮으면 잡아먹음 -> +30점, 먹힌 쪽은 0점
- 먹히면 5초 뒤 부활, 부활 뒤 3초 무적
- 300점에 먼저 닿으면 끝, 아니면 3분 뒤 점수가 제일 높은 사람이 1등
- 판 진행 중에도 매칭(M)이나 난입(J)으로 들어갈 수 있음 (방 하나에 10명까지)

## 7. 안정성, 보안

| 무엇 | 어떻게 |
| --- | --- |
| SQL 인젝션 | 모든 SQL 값은 `@파라미터` (문자열로 이어 붙이지 않음) |
| MongoDB 필터 | `Builders` + 람다 (`Filter.ElemMatch(x => x.Players, p => p.Nickname == nickname)`) |
| 비밀번호 | PBKDF2(SHA256, 소금 16바이트, 10만 번) 해시만 저장, 비교는 `FixedTimeEquals` |
| DB 비밀번호 | `dbsettings.json`에만 (.gitignore라 GitHub에 없음) |
| 아이디, 닉네임 | 허용 목록 -> 띄어쓰기, 구분 글자, 제어 문자(로그 인젝션) 막힘 |
| 비밀번호 대입 | 5번 틀리면 5분 동안 로그인 막기 (Redis). 없는 아이디도 셈 |
| 중복 로그인 | 서버 메모리 + Redis 잠금 (서버가 여러 대여도 막힘) |
| 이상한 패킷 | 길이 65535 넘으면 끊음, JSON 형식 오류 무시, 로그인 전 패킷 무시 |
| 요청 도배 | 한 접속이 1초에 패킷 10개 넘게 보내면 무시, 3번 쌓이면 끊음. DB를 쓰는 요청(로그인, 가입, 닉네임, 전적, 랭킹, 접속 중)은 0.5초에 1번 (`TooFast`) |
| 놀고 있는 접속 | 로그인 안 하고 60초, 대기실에서 10분 동안 아무것도 안 보내면 끊음 (판 중, 매칭 대기 중은 제외) |
| 바깥 접속 | 기본은 `127.0.0.1`만. 개발 중 실제로 인터넷 스캐너(이상한 길이, JSON 패킷)가 들어와서 바꿈 |
| 판 저장 실패 | 3번 재시도 뒤에도 실패하면 `failed_games.jsonl`(실행 폴더)에 남기고, 서버 시작 때와 30초마다 MySQL이 살아 있으면 다시 넣음 |
| 틱 | 고정 간격 루프(다음 틱 시각까지만 기다림). 33ms 넘게 걸린 틱은 노란 `[틱]` 경고 |

## 8. DB가 꺼졌을 때

| 꺼진 것 | 동작 | 다시 켜면 |
| --- | --- | --- |
| MySQL | 게임 계속. 판 저장은 3번 재시도 뒤 파일에 남김. 가입, 로그인, 전적은 `DbUnavailable`. 랭킹은 Redis로 보임 | 서버 재시작 없이 파일에 남은 판을 다시 넣음 |
| MongoDB | 게임 계속, 판 결과는 MySQL에 저장, 판 로그만 빠짐 | 서버 재시작 없이 다음 판부터 로그 저장 |
| Redis | 게임 계속. 랭킹은 MySQL에서, 접속 중 목록과 중복 로그인은 서버 메모리로, 로그인 실패 횟수 제한만 꺼짐 | 서버 재시작 없이 다시 붙고, 랭킹(MySQL)과 접속표, 로그인 잠금(메모리)을 원본으로 다시 채움 |

## 9. 부하 테스트 (FishGame.LoadTest)

봇 N명이 사람처럼 가입 -> 로그인 -> 닉네임 -> 랭킹 3번 -> 매칭 -> 0.1초마다 이동 -> 판 끝까지 합니다. 서버 규칙(DB 요청 0.5초 간격)을 지키는 정상 사용자 부하입니다.

- 실행 : 서버를 켜고 (`--round 60` 권장) `FishGame.LoadTest.exe` -> 봇 수 입력. 결과는 화면과 `부하테스트_결과.txt`
- 봇 계정은 `bot_001` ~. 끝나면 `Database/90_봇지우기.sql`(root로) + 주석에 있는 MongoDB 명령 + 서버 `rebuild`로 지움

같은 PC(localhost)에서 잰 결과 (실패, 끊김 0, 방 10개 동시까지)

| 봇 | 로그인 평균 | 랭킹 평균 (어디서) | 봇이 받은 STATE (초당) | 틱 평균 / 최대 |
| --- | --- | --- | --- | --- |
| 10명 (첫 실행) | 24.1ms | 6.0ms (Redis) | 21.9 | 0.63 / 7.83ms |
| 50명 | 14.4ms | 1.4ms (Redis) | 21.8 | 0.73 / 2.19ms |
| 100명 | 22.5ms | 1.6ms (Redis) | 21.8 | 0.86 / 2.37ms |
| 100명, Redis 끔 | 16.2ms | 2.6ms (MySQL) | 21.9 |  |
| 100명, 틱 고친 뒤 | 28.6ms | 2.7ms (Redis, 서버 막 켠 직후) | **30.2** | 0.76 / 3.90ms |
- **측정으로 찾은 문제** : STATE가 봇 수와 상관없이 초당 22번(기준 30번). 틱 계산은 1ms도 안 걸리는데, `Tick()` 뒤에 `Task.Delay(33)`으로 쉬는 방식이 윈도우 타이머(약 15.6ms 단위) 때문에 실제로 약 45ms를 쉬고 있었음 -> “다음 틱 시각”을 33ms씩 더해 두고 그때까지만 기다리는 고정 간격 루프로 바꿈 -> 초당 30.2번
- 랭킹 Redis vs MySQL (같은 서버, 100명) : 평균 1.6ms vs 2.6ms, 최대 5.8ms vs 12.2ms. 랭킹 인원이 100명 정도라 차이가 작음. 사람이 많을수록 MySQL의 “내 순위”(앞사람 COUNT)가 느려짐
- 로그인은 비밀번호 해시(10만 번)가 무겁지만 100명 동시에도 평균 20ms대

## 10. 폴더

| 폴더, 파일 | 내용 |
| --- | --- |
| `FishGame/FishGame.slnx` | 솔루션 (서버, 클라이언트, 부하 테스트) |
| `FishGame/FishGame.Server/` | 서버 |
| `FishGame/FishGame.Server/Db/` | MySQL (연결, 가입/로그인, 판 저장 큐, 전적, 랭킹 원본) |
| `FishGame/FishGame.Server/Cache/` | Redis (연결, 랭킹, 접속 중 목록, 로그인 잠금, 로그인 실패 횟수) |
| `FishGame/FishGame.Server/Mongo/` | MongoDB (판 로그 문서, 저장, 조회) |
| `FishGame/FishGame.TestClient/` | 콘솔 클라이언트 (`Program.cs` 네트워크, 패킷, 예측 / `Screen.cs` 맵, 로그 그리기) |
| `FishGame/FishGame.LoadTest/` | 부하 테스트 봇 |
| `FishGame/Database/00_setup.sql` | MySQL DB, 테이블 3개, 서버 전용 계정 |
| `FishGame/Database/90_봇지우기.sql` | 부하 테스트 봇 데이터 지우기 |
| `FishGame/스크린샷/` | 단계별 테스트 화면 (비밀번호는 가림) |
| `prompts.md` | AI(Claude) 프롬프트 |

### 주요 스크린샷

- 9단계 MySQL : `9-1_테이블3개`, `9-2_가입_닉네임_매칭_1`, `9-3_판끝_저장로그`, `9-4_전적조회_1판`
- 10단계 MongoDB : `10-2_저장후_MongoDB판로그`, `10-3_log_replay`, `10-4_A3_MySQL저장_Mongo실패`
- 11단계 Redis : `11-2b_Redis중지_MySQL에서읽음`, `11-4_4_다른서버잠금_막힘`, `11-5_4_Redis다시켜기_3명채움_T_Redis`
- 보안 : `보안_3_5번틀리면_TooManyAttempts`, `보안_7_이PC만_접속받기`
- 안정성 : `안정성_2_quit_MySQL꺼짐_파일에남김`, `안정성_3_MySQL다시켜기_파일에서다시넣음`, `안정성_4_로그인안하면60초_도배3번_끊음`
- 부하 : `부하_3_봇100명_Redis`, `부하_4b_Redis중지_봇100명_랭킹MySQL`, `부하_5_틱고친뒤_봇100명_STATE초당30번`
- 클라 예측 : `예측_1_지연켬_예측끔켬`

## 11. 만든 과정

- 1~8단계 : 접속, 로그인, 매칭, 판, 이동(UDP), 아이템, 잡아먹기, 난입 (DB 없이)
- 9단계 : MySQL (가입, 로그인, 판 결과 저장, 전적)
- 10단계 : MongoDB (판 로그 저장, log / replay, 꺼짐 테스트)
- 11단계 : Redis (랭킹, 접속 중 목록, 중복 로그인 잠금, 꺼짐 테스트)
- 마무리 : 클라 화면(맵 + 색깔 로그), 보안(Mongo 람다 필터, 허용 목록, 로그인 실패 잠금, 이 PC만 접속 받기), 안정성(저장 실패 파일, 안전한 종료, 통계, 도배 제한, 접속 정리), 부하 테스트와 틱 고정 간격, 클라 예측
- 커밋은 단계마다 `[FishGame] 단계 내용 : ...` 형식

서버 구조와 구현 순서는 제가 정하고 코드는 저와 Claude(AI)가 수정 및 작성했으며, 설계 후 단계마다 적용, 빌드, 테스트하며 진행했습니다.