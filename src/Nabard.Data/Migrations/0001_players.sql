create table players (
    id               text primary key,
    token_hash       bytea not null unique,            -- SHA-256 of the login token; the token itself is never stored
    name             text not null,
    trophies         integer not null default 0 check (trophies >= 0),
    wins             integer not null default 0,
    losses           integer not null default 0,
    clan_id          text,
    clan_joined_at   timestamptz,
    profile          text,                             -- the phone's own save, returned exactly as it was sent
    profile_ts       bigint not null default 0,
    profile_trophies integer not null default 0,       -- what the phone claims; never trusted
    suspended_until  timestamptz,
    suspended_reason text,
    muted_until      timestamptz,
    imported         boolean not null default false,
    created_at       timestamptz not null default now(),
    last_seen_at     timestamptz not null default now()
);
create index players_by_trophies on players (trophies desc, name);
create index players_by_clan on players (clan_id) where clan_id is not null;
create index players_by_name on players (lower(name) text_pattern_ops);

create table clans (
    id         text primary key,
    name       text not null unique,
    owner_id   text not null references players (id) deferrable initially deferred,
    created_at timestamptz not null default now()
);
alter table players add foreign key (clan_id) references clans (id);

create table clan_messages (
    id        bigint generated always as identity primary key,
    clan_id   text not null references clans (id) on delete cascade,
    player_id text references players (id) on delete set null,
    from_name text not null,
    text      text not null,
    sent_at   timestamptz not null default now()
);
create index clan_messages_latest on clan_messages (clan_id, id desc);

create table card_requests (
    id         text primary key,
    clan_id    text not null references clans (id) on delete cascade,
    player_id  text not null references players (id) on delete cascade,
    card       text not null,
    need       smallint not null check (need between 1 and 10),
    got        smallint not null default 0 check (got <= need),
    created_at timestamptz not null default now()
);
create index card_requests_by_clan on card_requests (clan_id, created_at desc);

create table card_donations (
    id         bigint generated always as identity primary key,
    request_id text not null references card_requests (id) on delete cascade,
    donor_id   text not null references players (id) on delete cascade,
    created_at timestamptz not null default now()
);
create index card_donations_by_request on card_donations (request_id, donor_id);

create table gifts (
    player_id text not null references players (id) on delete cascade,
    card      text not null,
    n         integer not null check (n > 0),
    from_name text not null,
    primary key (player_id, card)
);

create table matches (
    id         uuid primary key,
    mode       text not null check (mode in ('ranked', 'friendly', 'coop', 'four')),
    core       text not null,                          -- which Battle.cs and cards.json were in force
    seed       integer not null,
    setup      jsonb not null,                         -- decks and levels
    plays      jsonb not null,                         -- every accepted move, enough to play the match again
    winner     smallint not null,                      -- 0, 1, or -1 for a draw
    crowns     smallint[] not null,
    ticks      integer not null,
    reason     text not null,
    final_hash bigint not null,
    started_at timestamptz not null,
    ended_at   timestamptz not null default now()
);
create index matches_latest on matches (ended_at desc);

create table match_players (
    match_id  uuid not null references matches (id) on delete cascade,
    player_id text not null references players (id) on delete cascade,
    side      smallint not null,
    slot      smallint not null,
    trophies  integer not null default 0,              -- change caused by this match
    primary key (match_id, side, slot)
);
create index match_players_by_player on match_players (player_id);
