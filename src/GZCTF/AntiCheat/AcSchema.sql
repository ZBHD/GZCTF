-- AntiCheat v2 schema. 幂等，启动时执行。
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
ALTER TABLE ac.event ADD COLUMN IF NOT EXISTS user_id uuid;
ALTER TABLE ac.event ADD COLUMN IF NOT EXISTS client_ip text;
ALTER TABLE ac.event ADD COLUMN IF NOT EXISTS user_agent text;
CREATE INDEX IF NOT EXISTS ix_ac_event_lookup ON ac.event (game_id, participation_id, challenge_id, kind, ts);
CREATE INDEX IF NOT EXISTS ix_ac_event_ip ON ac.event (game_id, client_ip, ts DESC);

-- 提交特征
CREATE TABLE IF NOT EXISTS ac.sub
(
    id               bigserial PRIMARY KEY,
    submission_id    int         NOT NULL UNIQUE,
    game_id          int         NOT NULL,
    challenge_id     int         NOT NULL,
    participation_id int         NOT NULL,
    team_id          int         NOT NULL,
    user_id          uuid,
    ts               timestamptz NOT NULL,
    answer_hash      text        NOT NULL,
    result           smallint    NOT NULL
);
ALTER TABLE ac.sub ADD COLUMN IF NOT EXISTS client_ip text;
ALTER TABLE ac.sub ADD COLUMN IF NOT EXISTS user_agent text;
CREATE INDEX IF NOT EXISTS ix_ac_sub_window ON ac.sub (game_id, participation_id, challenge_id, ts);
CREATE INDEX IF NOT EXISTS ix_ac_sub_ip ON ac.sub (game_id, client_ip, ts DESC);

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
    detail       jsonb       NOT NULL,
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
ALTER TABLE ac.alert ADD COLUMN IF NOT EXISTS challenge_id int NOT NULL DEFAULT 0;
ALTER TABLE ac.alert ADD COLUMN IF NOT EXISTS hit_count int NOT NULL DEFAULT 1;
ALTER TABLE ac.alert ADD COLUMN IF NOT EXISTS last_hit_at timestamptz NOT NULL DEFAULT now();
ALTER TABLE ac.alert ADD COLUMN IF NOT EXISTS evidences jsonb NOT NULL DEFAULT '[]'::jsonb;

-- v2: 按 (game_id, rule, subject_type, subject_id, challenge_id) 去重，避免不同题目的作弊证据互相覆盖
DROP INDEX IF EXISTS ac.ux_ac_alert_open;
CREATE UNIQUE INDEX IF NOT EXISTS ux_ac_alert_open_v2
    ON ac.alert (game_id, rule, subject_type, subject_id, challenge_id) WHERE status = 0;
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

-- 风控隔离态（临时冻结比赛操作，展示“被反作弊系统检测，请等待工作人员处理”）
CREATE TABLE IF NOT EXISTS ac.quarantine
(
    id           bigserial PRIMARY KEY,
    game_id      int         NOT NULL,
    subject_type smallint    NOT NULL DEFAULT 1, -- 1 = Team, 2 = User
    subject_id   text        NOT NULL,
    alert_id     bigint,
    rule         text        NOT NULL,
    reason       text        NOT NULL,
    status       smallint    NOT NULL DEFAULT 1, -- 1=隔离中, 2=已放行, 3=已转正式处罚
    triggered_by text        NOT NULL DEFAULT 'system',
    triggered_at timestamptz NOT NULL DEFAULT now(),
    resolved_by  text,
    resolved_at  timestamptz,
    resolve_note text
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_ac_quarantine_active
    ON ac.quarantine (game_id, subject_type, subject_id) WHERE status = 1;
CREATE INDEX IF NOT EXISTS ix_ac_quarantine_lookup
    ON ac.quarantine (game_id, status, triggered_at DESC);

-- 白名单（测试队/出题人/校园网或线下赛共享 NAT 出口 IP）
CREATE TABLE IF NOT EXISTS ac.whitelist
(
    id         bigserial PRIMARY KEY,
    game_id    int         NOT NULL DEFAULT 0, -- 0 表示全局生效
    kind       text        NOT NULL,           -- 'team' | 'user' | 'ip_cidr'
    target     text        NOT NULL,
    note       text,
    created_by text,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (game_id, kind, target)
);

-- 默认配置
INSERT INTO ac.setting (key, value) VALUES
    ('rules.d01.enabled', 'true'::jsonb),
    ('rules.d01.score', '93'::jsonb),
    ('rules.d01b.enabled', 'true'::jsonb),
    ('rules.d01b.score', '85'::jsonb),
    ('rules.d01c.enabled', 'true'::jsonb),
    ('rules.d01c.score', '87'::jsonb),
    ('rules.d01c.min_solve_seconds', '5'::jsonb),
    ('rules.d01c.min_score_for_fast', '100'::jsonb),
    ('rules.d04.enabled', 'true'::jsonb),
    ('rules.d04.score', '45'::jsonb),
    ('rules.d04.wrong_threshold', '20'::jsonb),
    ('rules.d04.per_challenge_wrong_threshold', '10'::jsonb),
    ('rules.d04.window_minutes', '10'::jsonb),
    ('rules.d05.enabled', 'true'::jsonb),
    ('rules.d05.score', '95'::jsonb),
    ('limits.total_per_challenge', '30'::jsonb),
    ('limits.window_count', '12'::jsonb),
    ('limits.window_minutes', '10'::jsonb),
    ('alert.reopen_seconds', '60'::jsonb),
    ('alert.queue_cap', '200'::jsonb),
    ('quarantine.enabled', 'true'::jsonb),
    ('quarantine.auto_rules', '["D01","D05"]'::jsonb),
    ('quarantine.score_threshold', '90'::jsonb),
    ('quarantine.destroy_containers', 'true'::jsonb),
    ('quarantine.contact_hint', '"您的队伍已被反作弊系统检测异常，当前比赛操作已暂停，请等待工作人员核查处理。如有疑问请联系比赛裁判组。"'::jsonb),
    ('honeypot.shared_secret', '""'::jsonb)
ON CONFLICT (key) DO NOTHING;
