-- Several game servers: who waits where, and which server holds a room code. Lost in a crash on purpose; the phones ask again.
create unlogged table waiting_players (
    player_id text primary key, node text not null, trophies integer not null, cards integer not null, since timestamptz not null, at timestamptz not null default now()
);
create unlogged table open_rooms (code text primary key, node text not null, at timestamptz not null default now());

alter table server_status add node text not null default '', add slow_ms integer not null default 0, add errors integer not null default 0;

-- What a phone is, to find out which models fight a different battle.
alter table players add device text;
alter table match_players add device text, add app_version integer, add before integer;   -- trophies before the battle

create table alerts (
    key text primary key, title text not null, details text not null default '', since timestamptz not null default now(), seen_at timestamptz not null default now(),
    told_at timestamptz, ended_at timestamptz
);
create table jobs (name text primary key, last_ok timestamptz, last_failed timestamptz, problem text, took_ms integer not null default 0);

create table news (
    id bigint generated always as identity primary key, title text not null, text text not null, image text, published_at timestamptz, created_by text not null, created_at timestamptz not null default now(), updated_at timestamptz not null default now()
);
-- One row for a player who was offered advertising at least once: for comparing who comes back.
create table player_ads (player_id text primary key references players (id) on delete cascade, first_at timestamptz not null default now());
