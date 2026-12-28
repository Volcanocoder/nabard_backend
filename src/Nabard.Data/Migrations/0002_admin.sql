create table admins (
    id              integer generated always as identity primary key,
    username        text not null unique check (username = lower(username)),
    name            text not null,
    role            text not null check (role in ('owner', 'operator', 'support', 'finance')),
    password_hash   text not null,                      -- Argon2id with its settings and salt
    must_change     boolean not null default true,
    totp_secret     bytea,                              -- encrypted with the server's key, never plain
    totp_confirmed  boolean not null default false,
    totp_last_step  bigint not null default 0,          -- one code works once
    disabled        boolean not null default false,
    created_at      timestamptz not null default now(),
    last_login_at   timestamptz
);

create table admin_sessions (
    token_hash  bytea primary key,
    admin_id    integer not null references admins (id) on delete cascade,
    complete    boolean not null default false,         -- password and code both passed
    bad_codes   smallint not null default 0,
    ip          text not null,
    created_at  timestamptz not null default now(),
    last_seen_at timestamptz not null default now()
);

create table login_failures (
    username text not null,
    ip       text not null,
    at       timestamptz not null default now()
);
create index login_failures_recent on login_failures (at desc);

create table admin_audit (
    id           bigint generated always as identity primary key,
    at           timestamptz not null default now(),
    admin_id     integer references admins (id),          -- null: done on the server's command line
    admin_name   text not null,
    action       text not null,
    target       text not null,                         -- kind:id, like player:a1b2c3
    target_label text not null,
    reason       text not null,
    details      jsonb not null default '{}',
    ip           text not null
);
create index admin_audit_latest on admin_audit (id desc);
create index admin_audit_by_target on admin_audit (target, id desc);

-- The log only grows. Not even the panel's own code can rewrite it.
create function refuse_change() returns trigger language plpgsql as $$ begin raise exception 'admin_audit only grows'; end $$;
create trigger admin_audit_only_grows before update or delete or truncate on admin_audit for each statement execute function refuse_change();

create table store_releases (
    store           text primary key,
    latest_version  integer not null check (latest_version >= 1),
    minimum_version integer not null check (minimum_version >= 1),
    required_after  timestamptz,
    store_url       text,
    notes           text,
    check (minimum_version <= latest_version)
);
create table live_settings (key text primary key, value jsonb not null);

create table server_status (
    host text primary key, online integer not null, battles integer not null, core text not null, at timestamptz not null default now()
);

alter table players add name_locked boolean not null default false;   -- an admin chose the name

create table player_days (day date not null, player_id text not null references players (id) on delete cascade, primary key (day, player_id));
