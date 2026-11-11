-- AntiCheat v1 schema. 幂等，启动时执行。
CREATE SCHEMA IF NOT EXISTS ac;

-- 配置（管理员可改，5s 缓存）
CREATE TABLE IF NOT EXISTS ac.setting
(
    key        text PRIMARY KEY,
    value      jsonb       NOT NULL,
    updated_at timestamptz NOT NULL DEFAULT now(),
    updated_by text
);

-- flag 归属：动态题 participation_id = 队伍，静态题 = NULL
CREATE TABLE IF NOT EXISTS ac.flag
(
    id               bigserial PRIMARY KEY,
    game_id          int         NOT NULL,
    challenge_id     int         NOT NULL,
    participation_id int,
    flag_hash        text        NOT NULL,
    issued_at        timestamptz NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_ac_flag ON ac.flag (game_id, challenge_id, flag_hash);
CREATE INDEX IF NOT EXISTS ix_ac_flag_hash ON ac.flag (game_id, flag_hash);

-- 交互事件（D01c 的判定依据）
CREATE TABLE IF NOT EXISTS ac.event
(
    id               bigserial PRIMARY KEY,
    game_id          int         NOT NULL,
    participation_id int         NOT NULL,
    challenge_id     int         NOT NULL,
    kind             text        NOT NULL,
    ts               timestamptz NOT NULL DEFAULT now(),
    payload          jsonb
);
CREATE INDEX IF NOT EXISTS ix_ac_event_lookup ON ac.event (game_id, participation_id, challenge_id, kind, ts);

-- 提交特征
CREATE TABLE IF NOT EXISTS ac.sub
(
    id            bigserial PRIMARY KEY,
    submission_id int         NOT NULL UNIQUE,
    game_id       int         NOT NULL,
    challenge_id  int         NOT NULL,
    participation_id int      NOT NULL,
    team_id       int         NOT NULL,
    user_id       uuid,
    ts            timestamptz NOT NULL,
    answer_hash   text        NOT NULL,
    result        smallint    NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_ac_sub_window ON ac.sub (game_id, participation_id, challenge_id, ts);

-- 告警：不自动消失。status 只能由人推进。
CREATE TABLE IF NOT EXISTS ac.alert
(
    id           bigserial PRIMARY KEY,
    game_id      int         NOT NULL,
    level        text        NOT NULL,
    rule         text        NOT NULL,
    subject_type smallint    NOT NULL,
    subject_id   int         NOT NULL,
    subject_name text,
    score        int         NOT NULL,
    title        text        NOT NULL,
    detail       jsonb        NOT NULL,
    status       smallint    NOT NULL DEFAULT 0,
    ack_by       text,
    ack_at       timestamptz,
    handled_by   text,
    handled_at   timestamptz,
    action       text,
    reason       text,
    resolution   text,
    raised_at    timestamptz NOT NULL DEFAULT now(),
    updated_at   timestamptz NOT NULL DEFAULT now()
);
-- 同一规则 × 同一对象只允许一条未关闭告警；重开 = 冲突时抬分
CREATE UNIQUE INDEX IF NOT EXISTS ux_ac_alert_open ON ac.alert (game_id, rule, subject_type, subject_id) WHERE status = 0;
CREATE INDEX IF NOT EXISTS ix_ac_alert_queue ON ac.alert (game_id, status, raised_at DESC);

-- 处置流水（含 before/after，可回滚）
CREATE TABLE IF NOT EXISTS ac.action
(
    id           bigserial PRIMARY KEY,
    alert_id     bigint,
    actor        text        NOT NULL,
    action       text        NOT NULL,
    before_state jsonb,
    after_state  jsonb,
    created_at   timestamptz NOT NULL DEFAULT now()
);

-- 默认配置
INSERT INTO ac.setting (key, value) VALUES
    ('rules.d01.enabled', 'true'::jsonb),
    ('rules.d01.score', '93'::jsonb),
    ('rules.d01b.enabled', 'true'::jsonb),
    ('rules.d01b.score', '85'::jsonb),
    ('rules.d01c.enabled', 'true'::jsonb),
    ('rules.d01c.score', '87'::jsonb),
    ('rules.d04.enabled', 'true'::jsonb),
    ('rules.d04.score', '45'::jsonb),
    ('rules.d04.wrong_threshold', '20'::jsonb),
    ('rules.d04.window_minutes', '10'::jsonb),
    ('limits.total_per_challenge', '30'::jsonb),
    ('limits.window_count', '12'::jsonb),
    ('limits.window_minutes', '10'::jsonb),
    ('alert.reopen_seconds', '60'::jsonb),
    ('alert.queue_cap', '200'::jsonb)
ON CONFLICT (key) DO NOTHING;
