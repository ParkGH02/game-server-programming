# 게임 서버 면접 Q&A (FishGame으로 답하기)

12-08 정리. 기말 공부 + 보고서 "설계 이유" + 나중에 면접 준비용.

## 답하는 순서

1. **개념 한 줄** : 무엇인지
2. **왜 문제인지** : 안 하면 어떻게 되는지
3. **내 프로젝트에서** : FishGame에서 실제로 어떻게 했는지 (파일 이름까지)
4. **한계, 겪은 일** : 단점이나 실제로 부딪힌 일

3, 4번이 있으면 "외운 사람"이 아니라 "직접 만들어 본 사람"으로 보임.
FishGame에서 실제로 겪은 일 (좋은 답 재료):
- 인터넷 스캐너(35.210.103.88)가 이상한 패킷을 보냄 -> 길이 검사로 막음, 그 뒤 기본 127.0.0.1로만 열기
- Redis를 껐다 켰더니 랭킹이 비어 있었음 -> 재연결 때 MySQL 원본으로 다시 채우게 바꿈
- 첫 랭킹 측정 Redis 4.1ms vs MySQL 72.4ms는 첫 연결 시간 때문이었음 (두 번째는 1.6 vs 1.7ms)
- MySQL을 끈 채로 판이 끝나서 그 판이 사라짐 -> 파일에 남겼다가 다시 넣게 바꿈


## 1. TCP로 두 번 보낸 게 한 번에 왔다. 왜?

**한 줄** : TCP는 메시지가 아니라 바이트가 이어진 스트림이라 Send 경계를 기억하지 않음.

- 받는 쪽 OS 버퍼에 두 개가 쌓여 있으면 Receive 한 번에 둘 다 읽힘
- 보내는 쪽도 Nagle 알고리즘으로 작은 것들을 묶어 보내기도 함
- 반대로 하나가 두 번에 나눠 오기도 함
- 그래서 받는 쪽이 직접 "어디까지가 한 메시지인지" 잘라야 함

**FishGame** (`PacketHelper.cs`)
- 보낼 때 `[본문 길이 4바이트][JSON 본문]`
- 받을 때 4바이트 먼저 -> 길이 N -> N바이트를 다 받을 때까지 반복 (`ReceiveExactAsync`)
- 길이가 0 이하이거나 65535(MAX_BODY) 넘으면 비정상 패킷으로 보고 끊음 -> 스캐너가 보낸 `83952406` 같은 값을 막음
- UDP는 메시지 단위라 경계 문제가 없음 -> UDP(`MOVE|id|...`)에는 길이 헤더 없음

**꼬리 질문** : "Nagle은 끄는 게 좋은가?" -> 작은 패킷을 바로 보내야 하는 게임은 `NoDelay = true`로 끄기도 함. 대신 패킷 수가 늘어남.


## 2. async/await가 스레드를 아끼는 이유

**한 줄** : 기다리는 동안 스레드를 붙잡지 않고 반납하기 때문.

- 동기 `Receive()` : 데이터 올 때까지 스레드가 멈춰 있음 -> 접속 100명 = 스레드 100개, 대부분 그냥 기다리기만 함
- `await ReceiveAsync()` : OS에 "오면 알려줘" 맡기고 스레드는 스레드 풀로 돌아감 -> 도착하면(윈도우는 IOCP) 아무 스레드가 await 다음 줄부터 이어서 실행
- 기다리는 동안 스레드 0개 -> 접속이 많아도 스레드 몇 개로 충분
- 비유 : 테이블마다 웨이터가 서서 기다리기 vs 진동벨

**FishGame**
- `ClientSession.RunAsync` : 접속마다 돌지만 스레드를 따로 안 만듦
- `SaveQueue` : MySQL, MongoDB를 기다리는 동안 스레드를 안 잡음

**주의**
- async는 I/O 대기를 아끼는 것. 계산(CPU 작업)을 빠르게 해 주지는 않음
- `.Result`, `.Wait()`로 억지로 기다리면 스레드를 다시 붙잡음 -> 끝까지 `await`로 이어야 함


## 3. 위치 동기화에 UDP를 쓰는 이유

**한 줄** : 위치는 최신 값만 의미 있어서, 기다리지 않는 UDP가 맞음.

- TCP는 패킷 하나가 사라지면 다시 받을 때까지 뒤 패킷도 다 기다림 (Head-of-Line 블로킹) -> 화면이 멈췄다가 휙 움직임
- 위치 4가 이미 왔으면 사라진 위치 2는 필요 없는 옛날 값
- UDP는 빠져도 다음 위치가 곧 와서 덮어씀, 재전송, 순서 맞추기가 없어서 지연이 작고 일정함
- 대신 꼭 도착해야 하는 사건은 TCP

**FishGame**
| | UDP 7778 | TCP 7777 |
|---|---|---|
| 내용 | `MOVE`, `STATE`, `ITEMS` | 로그인, 매칭, 판 시작/끝, 킬, 부활, 점수, 전적, 랭킹 |
| 성격 | 계속 새로 보냄, 빠져도 됨 | 한 번 일어나는 사건, 꼭 도착 |

- 서버는 틱마다 `STATE`로 전체 위치를 통째로 보냄 -> 하나만 받아도 화면이 맞음
- `MOVE`에 `seq`, `STATE`에 `AckSeq` (서버가 어디까지 처리했나)
- UDP는 보낸 사람을 속이기 쉬워서 검사 (`UdpServer.cs`) : TCP 접속 IP와 같은지, HELLO로 등록한 주소인지, 한 칸 이내인지, 큐 5개까지


## 4. 클라 위치를 믿으면 생기는 일

**한 줄** : 클라 값은 조작될 수 있어서 그대로 믿으면 치트가 통함.

- 순간이동, 스피드핵(한 번에 여러 칸), 벽 통과, 맵 밖
- 아이템 위치로 순간이동해서 독식
- 상대 옆으로 순간이동해서 잡아먹기, 큰 물고기를 순간이동으로 피하기
- 남의 번호로 위치를 보내서 남을 엉뚱한 데로
- 조작된 점수가 MySQL, Redis 랭킹에 그대로 남음

**FishGame : 서버 권위**
- 클라는 위치를 안 보냄. `MOVE|id|seq|dx|dy`로 방향(-1, 0, 1)만
- 위치, 충돌, 아이템, 킬, 점수는 전부 서버 `GameLoop` 틱에서 계산
- `UdpServer.cs` 검사 : dx, dy 1 넘으면 버림 / 접속 IP 다르면 버림 / 등록 주소 아니면 버림 / 큐 5개 넘으면 옛것 버림
- `GameLoop.MovePlayers` : 틱당 입력 최대 하나 + 걸음 쿨타임 -> 입력을 빨리 보내도 안 빨라짐, `Math.Clamp`로 맵 밖 막음

**단점과 꼬리 질문** : 서버를 거쳐야 화면이 바뀌어서 왕복 지연만큼 늦음 -> 실제 게임은 클라 예측(먼저 움직이는 척) + 서버 결과로 고치기. `seq`, `AckSeq`가 그 자리.


## 5. 틱 루프에 lock이 없어도 되는 이유

**한 줄** : 판 데이터를 만지는 게 그 방의 틱 하나뿐이라, 동시에 건드리는 쪽이 없음.

- 판 상태의 주인은 틱 하나 : `_players`, `_items`는 `GameLoop.Tick()` 안에서만 읽고 씀
- 바깥은 큐로만 : 다른 스레드는 `ConcurrentQueue`에 넣기만, 틱이 자기 차례에 꺼냄
  - 이동 : UDP 스레드 -> `MoveQueue` -> 틱
  - 들어오기/나가기 : Matchmaker -> `_joins`, `_leaves` -> 틱 시작 때 `ApplyJoinLeave`
- 신호 하나는 `volatile` : 서버 종료 때 `_endRequested = true`만 켜고 틱이 다음에 봄
- 틱은 겹쳐 돌지 않음 : `Tick()` -> `await Task.Delay(33ms)` -> `Tick()`. await 뒤에 스레드가 바뀔 수는 있어도 동시에 두 개는 없음
- 방끼리는 데이터를 안 나눔 : 방마다 `GameLoop`가 따로

**좋은 점** : 기다림 없음, 데드락 불가능, 코드 단순, 틱 빠름 (측정 평균 0.32ms, 한계 33ms)

**lock이 있는 곳** : `Matchmaker`(여러 세션이 동시에 M), `ServerStats`(여러 방 틱이 동시에 더함) -> 여럿이 같이 쓰는 데에만


## 6. 패킷을 직렬화하는 이유 (lock을 걸고 여러 스레드로 처리하면 생기는 문제)

**한 줄** : 여러 스레드가 lock 잡고 같이 고치지 말고, 큐로 줄 세워서 한 곳에서 처리.

lock을 걸고 받은 스레드가 바로 처리하면:
1. 데드락 : A는 방 lock 잡고 플레이어 lock 기다림, B는 반대 -> 둘 다 멈춤
2. 경합 : lock 앞에 줄 서서 기다림, 스레드는 많은데 일하는 건 하나
3. 순서 꼬임 : 같은 사람의 "오른쪽", "위"가 다른 스레드에서 처리되면 순서가 바뀔 수 있음
4. lock 빼먹기 : 가끔만 터지고 재현 안 되는 버그

**직렬화** : 받는 쪽은 큐에 넣기만 -> 처리는 하나가 순서대로 -> lock 필요 없음, 순서 보장

**FishGame**
- 받는 쪽(여럿) : UDP 스레드, 세션 TCP 받기, Matchmaker
- 큐 : `MoveQueue`, `_joins`, `_leaves`, `_endRequested`
- 처리(하나) : 그 방의 `GameLoop.Tick()`
- 세션도 같음 : 한 세션의 TCP 패킷은 `RunAsync`가 받기 -> 처리 -> 다음 받기 순서 -> 도배 카운터도 lock 없이
- 판 저장도 같음 : `SaveQueue` 작업자 하나 (9번)


## 7. SQL 인젝션이 뭐고 어떻게 막나

**한 줄** : 입력이 SQL 문장의 일부로 끼어들어서 다른 SQL이 실행되는 공격.

```csharp
// 위험 : 이어 붙이기
"SELECT * FROM players WHERE login_id = '" + loginId + "'"
// 입력 ' OR '1'='1  ->  WHERE login_id = '' OR '1'='1'  -> 모든 계정
// 입력 '; DROP TABLE players; --  -> 테이블 삭제 시도
```

원인 : DB가 어디까지가 명령이고 어디부터가 값인지 구분 못 함 (`'`가 문자열을 닫음)

**막는 법**
1. 파라미터 쿼리 (제일 중요) : `WHERE login_id = @loginId` + `Parameters.AddWithValue` -> 값은 무조건 값으로만
2. 입력 허용 목록 : `'` 같은 글자가 아예 못 들어옴 (보조)
3. 최소 권한 계정 : 뚫려도 피해 작게
4. 에러 숨기기 : DB 에러 내용을 클라에 안 보냄

**FishGame**
- SQL 25군데 전부 `@파라미터` (`LIMIT`도 `@count`)
- 아이디 : 영어, 숫자, `_` 4~20자 / 닉네임 : 한글, 영어, 숫자, `_` 2~12자
- `fish_server` 계정 : SELECT, INSERT, UPDATE만 (DELETE, DROP 없음)
- 클라에는 `DbUnavailable` 코드만
- MongoDB도 같은 원리 : 문자열 필터 대신 빌더 람다 `Filter.ElemMatch(x => x.Players, p => p.Nickname == nickname)` (12-07 교수님 말씀 반영)


## 8. 트랜잭션이 필요한 순간

**한 줄** : 여러 SQL이 "전부 되거나 전부 안 되거나" 해야 할 때 (반만 되면 데이터가 틀어질 때).

- BEGIN -> 다 성공하면 COMMIT, 하나라도 실패하면 ROLLBACK. 원자성(ACID의 A)
- 예 : 계좌 이체, 아이템 거래, 상점 구매(골드 빼기 + 아이템 넣기)

**FishGame** (`Db/GameRepository.cs` `SaveAsync`)
1. `games` INSERT -> gid
2. `game_records` 사람마다 INSERT
3. `players` 누적 UPDATE (최고 점수 `GREATEST`, 킬, 데스, 아이템, 판 수)
- 트랜잭션 하나로 묶음 -> "판만 있고 결과 없는" 반쪽 기록이 안 생김
- 실패하면 `throw` -> 저장 큐가 3번 다시 -> 그래도 안 되면 파일에 남김 -> 다시 넣어도 중복 없이 깨끗

**필요 없을 때** : SQL 하나(가입 INSERT, 닉네임 UPDATE), 조회만

**주의**
- 짧게. 길게 잡으면 그동안 줄이 잠김 -> 안에서 네트워크 대기, 사용자 입력 금지
- MySQL 트랜잭션은 MySQL 안에서만. Redis, MongoDB까지 묶을 수 없음 -> MySQL을 원본으로, 나머지는 실패해도 로그 + 나중에 원본으로 다시 채우기


## 9. 판 저장을 왜 큐로 넘기나

**한 줄** : 틱이 DB를 기다리면 안 되기 때문 (게임과 DB를 떼어 놓기).

- 판 끝은 틱 안. 틱은 33ms마다 돌아야 함
- MySQL 저장은 평소 수 ms ~ 수십 ms, 느리거나 꺼지면 타임아웃으로 몇 초 + 3번 재시도 -> 그동안 방이 멈춤

**큐로 넘기면**
1. 틱은 `Saves.Enqueue(record)`만 (거의 0ms)
2. `SaveQueue` 작업자 하나가 뒤에서 MySQL -> Redis -> MongoDB
3. 작업자가 하나라 판 저장이 일렬 -> 같은 사람 누적이 꼬이지 않음
4. 실패 처리가 한 곳 : 3번 재시도 -> `failed_games.jsonl` -> 시작 때 + 30초마다 다시 넣기
5. DB가 죽어도 게임은 계속 (테스트 A)
6. `quit` 하면 큐를 다 비우고 끔 (`CompleteAsync`)

```
GameLoop 틱 (방마다)        SaveQueue 작업자 (하나)
판 끝 -> Enqueue  ───────>  MySQL(트랜잭션) -> Redis 랭킹 -> MongoDB 로그
바로 다음 틱                 실패 -> 3번 -> 파일 -> 30초마다 다시 넣기
```

**한계** : 판 끝나자마자 H를 누르면 아직 없을 수 있음(몇 ms) / 창을 강제로 닫으면 큐(메모리)에 있던 판은 사라짐 -> 그래서 `quit`, Ctrl+C로 안전하게 끄게 함


## 10. 내 순위를 Redis로 하는 이유

**한 줄** : "나는 몇 등?"은 MySQL에선 앞사람을 다 세야 하는데, Redis ZSET은 항상 정렬돼 있어서 바로 나옴.

- MySQL (`RankingRepository.FindMeAsync`) : 내 점수 찾기 -> 나보다 높은 사람 `COUNT(*)` -> +1
  - 100만 명 중 50만 등이면 50만 줄을 셈. 인덱스가 있어도 "세기"는 줄 수만큼
  - 모든 사람이 T 누를 때마다, 판 끝날 때마다
- Redis (`RankingCache`) : `ZREVRANK fish:rank:best 닉네임`
  - 넣을 때부터 정렬 유지, 스킵 리스트가 "몇 명 있나"를 같이 기억 -> O(log N)
  - 메모리라 디스크도 안 읽음

| | MySQL | Redis ZSET |
|---|---|---|
| TOP 10 | 인덱스로 빠름 | 빠름 |
| 내 순위 | COUNT, 사람 수에 비례 | ZREVRANK, O(log N) |
| 위치 | 디스크, 원본 | 메모리, 사본 |

**원본은 MySQL** : Redis는 꺼지면 날아갈 수 있음 (11-5에서 실제로 비어 있었음) -> `players.best_score`가 원본, Redis는 다시 채울 수 있는 사본

**솔직한 한계** : 지금은 3명이라 차이 없음 (1.6 vs 1.7ms). "몇 배 빠르다" 쓰면 안 됨. 사람이 많아야 차이가 남 -> 부하 테스트 봇으로 재 볼 것


## 11. Redis가 꺼지면 랭킹은 어떻게 가져오나

**한 줄** : MySQL(원본)에서 같은 모양으로 읽음. 다시 켜지면 MySQL로 Redis를 다시 채움.

**조회** (`ClientSession.HandleRankingAsync`)
1. `RedisStore.IsAvailable`이면 Redis에서 TOP 10, 내 순위, 전체 인원
2. 꺼져 있거나 `RedisException`, `TimeoutException`이면 MySQL로
3. `FillRanking`으로 같은 패킷 모양 -> 클라는 어디서 왔는지 몰라도 됨 (`Source`에 "Redis"/"MySQL", 테스트용)
4. MySQL까지 죽으면 `DbUnavailable`

**꺼진 동안 판이 끝나면** : MySQL 저장은 그대로, Redis 갱신만 건너뜀

**다시 켜지면** : `RedisStore.Reconnected` -> `RankingCache.SyncAsync` -> MySQL로 통째로 다시 채움 (`MySQL -> Redis 3명 채움`)
- 수업 코드와 다른 점 : 수업 코드는 다시 연결만. 실제로 껐다 켜니 비어 있어서 항상 원본으로 덮어쓰게 함

**스크린샷** : `11-2b_Redis중지_MySQL에서읽음`, `11-2b_Redis다시켜기_Redis에서읽음`, `11-5_3`, `11-5_4`


## 12. 판 로그를 MongoDB에 둔 이유

**한 줄** : 모양이 제각각인 사건 묶음을 한 번에 쓰고 한 번에 읽는 데이터라서.

- 판 하나에 사건 수십~수백 개 : 아이템, 잡아먹기, 죽음/부활, 1등 바뀜, 난입/나감, 치트 의심
- 사건마다 칸이 다름
- 판 끝에 통째로 저장, `log 닉네임`, `replay 판번호`로 통째로 읽음

**MongoDB** (`fish_logs`)
- 판 하나 = 문서 하나 (`gid`, 시각, `players` 배열, `events` 배열 임베드)
- 사건 모양이 달라도 그냥 넣음, 종류를 늘려도 테이블 안 고침
- `InsertOne` 한 번, 조회도 문서 하나, JOIN 없음

**MySQL이었다면** : 사건마다 INSERT 수백 번 / NULL 가득한 테이블 하나 또는 종류별 테이블 + JOIN / 원본 DB가 무거워짐

**잃어도 괜찮음** : 점수, 순위, 킬 수는 MySQL `game_records`에 트랜잭션으로 이미 저장. 판 로그는 다시 보기, 치트 확인용 참고 기록. `gid`로 연결, gid unique 인덱스 (11000은 "이미 있음")

**원칙 (교수님 강조)** : 틱에서 MongoDB 안 기다림 (메모리 List -> 판 끝 저장 큐) / 저장 순서 MySQL -> Redis -> MongoDB, Mongo 실패는 로그만 / Mongo 꺼져도 서버 켜지고 게임 됨

**세 DB 고르는 기준**
1. 잃으면 안 되고 다른 데이터와 맞아야 함 -> MySQL (계정, 전적, 누적)
2. 아주 자주 읽거나 순위, 잃어도 다시 채울 수 있음 -> Redis (랭킹, 접속 중, 로그인 잠금)
3. 한 판 안의 사건, 모양 제각각, 통째로 쓰고 읽음 -> MongoDB (판 로그)


## 13. 아이템(보석)을 먹으면 서버에서 일어나는 일

**한 줄** : 클라는 이동만 보내고, 서버 틱이 "덩치 안에 들어왔나"를 계산해서 처리함.

0. 클라 : `MOVE|id|seq|dx|dy` (UDP) -> `UdpServer` 검사 -> `MoveQueue`
1. 걸음 (`MovePlayers`) : 틱당 입력 최대 하나, `seq` 이하 버림, `Math.Clamp`, 걸음 쿨타임
2. 먹기 (`EatItems`) : `CanReach` (`dx² + dy² <= 반지름²`, 점수가 클수록 반지름 큼)
   - `_items`에서 지움
   - `AddScore(10)` + 이번 판 최고 점수(`BestScore`) 갱신
   - `ItemsEaten++`
   - 방 전체에 TCP `ITEM_TAKEN` (점수는 꼭 도착해야 해서 TCP)
   - 판 로그 `AddEvent("item", ...)`
   - 같은 틱에 둘이 닿으면 먼저 확인한 사람 (틱 하나가 순서대로라 둘 다 먹을 수 없음)
3. 같은 틱 나머지 : `CheckKills`(커진 덩치 바로 반영), `CheckLeader`, 300점이면 `End(ScoreReached)`
4. 다음 틱 : `FillItems`로 15개 다시 채움
5. 알리기 (UDP) : `STATE|AckSeq|id,x,y,점수|...`, `ITEMS|아이템id,x,y|...`
6. 판 끝 : MySQL `game_records.items_eaten`, `players.total_items`, `best_score` / Redis 랭킹 / MongoDB `item` 사건


## 더 준비할 단골 질문 (FishGame으로 답할 수 있는 것)

- **네트워크** : TCP vs UDP 차이, Nagle, 서버 권위 + 클라 예측, 지연 보정
- **동시성** : 데드락 조건과 막는 법, `lock` vs `ConcurrentQueue` vs `Interlocked` vs `volatile`, async/await와 IOCP
- **DB** : 인덱스가 왜 빠른가 (`ix_players_best`), 트랜잭션 격리 수준, 캐시와 원본이 안 맞을 때 (재연결 때 원본으로 덮어씀), MySQL vs NoSQL 고르는 기준
- **안정성** : DB가 죽으면 게임은 (테스트 A, 저장 실패 파일), 서버 안전하게 끄기 (`quit`), 도배 막기 (1초 10개, DB 요청 0.5초 1번), 중복 로그인 막기 (Redis `fish:login:{DB 번호}` NX EX 60)
- **보안** : 비번 저장 (PBKDF2 + 솔트), SQL 인젝션, 패킷 조작, 로그인 5번 실패 잠금
- **성능** : 틱 시간 재기 (Stopwatch, 33ms 넘으면 경고), 부하 테스트
