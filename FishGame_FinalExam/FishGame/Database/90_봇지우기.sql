-- 부하 테스트 봇 지우기 (FishGame.LoadTest가 만든 bot_001 ~ 계정과 그 판)
-- MySQL Workbench에서 root로 실행 (서버 계정 fish_server는 DELETE 권한이 없음)
-- 순서: 판 결과 -> 봇만 있던 판 -> 계정 (FK 때문에 이 순서)
-- 지운 뒤 할 것:
--   1. MongoDB 판 로그 : Compass 아래 _MONGOSH 탭에서
--        use fishgame
--        db.fish_logs.deleteMany({ "players.nickname": /^봇[0-9]{3}$/ })
--   2. Redis 랭킹 : 서버 창에서 rebuild (MySQL 원본으로 다시 채움, 서버를 다시 켜도 됨)

USE fishgame;
SET SQL_SAFE_UPDATES = 0;   -- Workbench 안전 모드가 키 없는 DELETE를 막아서 잠깐 끔

-- 1. 봇의 판 결과
DELETE gr FROM game_records gr
JOIN players p ON p.player_id = gr.player_id
WHERE p.login_id LIKE 'bot\_%';

-- 2. 결과가 하나도 안 남은 판 (= 봇만 있던 판)
DELETE g FROM games g
LEFT JOIN game_records gr ON gr.gid = g.gid
WHERE gr.gid IS NULL;

-- 3. 봇 계정
DELETE FROM players WHERE login_id LIKE 'bot\_%';

SET SQL_SAFE_UPDATES = 1;

-- 확인 (봇 0명이면 끝)
SELECT COUNT(*) AS 남은_봇 FROM players WHERE login_id LIKE 'bot\_%';
SELECT COUNT(*) AS 사람, (SELECT COUNT(*) FROM games) AS 판 FROM players;
