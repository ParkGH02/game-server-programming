-- FishGame DB 준비
-- MySQL Workbench에서 root로 접속해서 처음부터 끝까지 실행
-- 다시 실행하면 처음 상태로 돌아감 (DB를 지우고 새로 만듦)
-- 만드는 것: 1. DB fishgame / 2. 테이블 3개 / 3. 서버 전용 계정 fish_server

DROP DATABASE IF EXISTS fishgame;
CREATE DATABASE fishgame;
USE fishgame;


-- 2-1. players : 사람 1명의 지금 상태 (가입 때 INSERT, 판 끝날 때 누적 UPDATE)
CREATE TABLE players (
    player_id      INT           NOT NULL AUTO_INCREMENT,
    login_id       VARCHAR(20)   NOT NULL,
    password_hash  VARCHAR(255)  NOT NULL,
    nickname       VARCHAR(12)   NULL,                 -- 가입 뒤에 정함 (NULL = 아직 없음)
    best_score     INT           NOT NULL DEFAULT 0,   -- 지금까지 최고 점수
    total_kills    INT           NOT NULL DEFAULT 0,
    total_deaths   INT           NOT NULL DEFAULT 0,
    total_items    INT           NOT NULL DEFAULT 0,
    play_count     INT           NOT NULL DEFAULT 0,
    created_at     DATETIME      NOT NULL DEFAULT CURRENT_TIMESTAMP,
    last_login_at  DATETIME      NULL,
    PRIMARY KEY (player_id),
    UNIQUE KEY uq_players_login_id (login_id),
    UNIQUE KEY uq_players_nickname (nickname),         -- NULL은 여러 개 있어도 됨
    KEY ix_players_best (best_score DESC, player_id)   -- TOP 10 랭킹용
);

-- 2-2. games : 판 1개 기록 (INSERT만)
CREATE TABLE games (
    gid         INT       NOT NULL AUTO_INCREMENT,
    started_at  DATETIME  NOT NULL,
    ended_at    DATETIME  NOT NULL,
    end_reason  TINYINT   NOT NULL,                    -- 0 TimeOver, 1 ScoreReached, 2 ServerStop
    PRIMARY KEY (gid)
);

-- 2-3. game_records : 판 하나에서 한 사람의 결과 (INSERT만)
CREATE TABLE game_records (
    gid          INT  NOT NULL,
    player_id    INT  NOT NULL,
    final_score  INT  NOT NULL,
    ranking      INT  NOT NULL,                        -- rank는 예약어라 ranking
    kills        INT  NOT NULL DEFAULT 0,
    deaths       INT  NOT NULL DEFAULT 0,
    items_eaten  INT  NOT NULL DEFAULT 0,
    best_score   INT  NOT NULL DEFAULT 0,              -- 이번 판 죽기 전 최대 점수
    PRIMARY KEY (gid, player_id),
    KEY ix_game_records_player (player_id, gid),       -- 내 전적 조회용
    CONSTRAINT fk_game_records_game   FOREIGN KEY (gid)       REFERENCES games (gid),
    CONSTRAINT fk_game_records_player FOREIGN KEY (player_id) REFERENCES players (player_id)
);


-- 3. 서버 전용 계정
--    root 대신 이 계정으로 접속. 읽기, 넣기, 고치기만 줌 (지우기, 테이블 삭제 권한 없음)
--    비밀번호는 Workbench에서 실행할 때만 바꿔 쓰고, 이 파일에는 저장하지 않음
DROP USER IF EXISTS 'fish_server'@'localhost';
CREATE USER 'fish_server'@'localhost' IDENTIFIED BY '비밀번호';
GRANT SELECT, INSERT, UPDATE ON fishgame.* TO 'fish_server'@'localhost';

-- 확인
SHOW TABLES;
SHOW GRANTS FOR 'fish_server'@'localhost';