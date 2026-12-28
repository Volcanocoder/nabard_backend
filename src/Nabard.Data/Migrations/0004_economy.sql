create table wallets (
    player_id  text primary key references players (id) on delete cascade,
    gold       bigint not null check (gold >= 0),
    gems       bigint not null check (gems >= 0),
    steel      bigint not null check (steel >= 0),
    xp         integer not null default 0,
    state      jsonb not null default '{}',            -- decks, missions, daily gift, road, pass: small things that belong to one player
    flagged    text,                                   -- why an admin should look at this account
    created_at timestamptz not null default now()
);

-- One row for each change of gold, gems, steel or a card's shards ('card:rostam'). The sum of a player's rows is the balance.
create table ledger (
    id        bigint generated always as identity primary key,
    player_id text not null references players (id) on delete cascade,
    currency  text not null,
    delta     bigint not null,
    balance   bigint not null check (balance >= 0),
    reason    text not null,
    ref       text not null default '',
    admin_id  integer references admins (id),
    at        timestamptz not null default now()
);
create index ledger_by_player on ledger (player_id, id desc);
create index ledger_by_time on ledger (at desc);
create function refuse_ledger_change() returns trigger language plpgsql as $$ begin raise exception 'ledger only grows'; end $$;
create trigger ledger_never_changes before update on ledger for each statement execute function refuse_ledger_change();

-- The answer to every changing request, so the same request sent twice counts once.
create table player_requests (
    player_id text not null references players (id) on delete cascade,
    key       text not null,
    answer    json not null,                           -- json, not jsonb: given back letter for letter
    at        timestamptz not null default now(),
    primary key (player_id, key)
);
create index player_requests_old on player_requests (at);

create table player_cards (
    player_id text not null references players (id) on delete cascade,
    card      text not null,
    level     smallint not null,
    shards    integer not null default 0 check (shards >= 0),
    armor     smallint not null default 0,
    power     smallint not null default 0,
    evolved   boolean not null default false,
    used      integer not null default 0,              -- times played, for mastery
    mastery   smallint not null default 0,             -- mastery rewards taken
    primary key (player_id, card)
);

create table player_chests (
    player_id  text not null references players (id) on delete cascade,
    slot       smallint not null check (slot between 0 and 3),
    type       smallint not null,
    started_at timestamptz,
    primary key (player_id, slot)
);

-- A battle against the computer: the server deals it, the phone plays it, the server plays the phone's moves again.
create table solo_battles (
    id          uuid primary key,
    player_id   text not null references players (id) on delete cascade,
    core        text not null,
    setup       jsonb not null,
    created_at  timestamptz not null default now(),
    finished_at timestamptz,
    winner      smallint,
    crowns      smallint
);
create index solo_battles_by_player on solo_battles (player_id, created_at desc);

alter table match_players add used jsonb not null default '{}';     -- card -> times played

-- Numbers that change without a new APK. Exactly one published version of each kind; none: the built-in numbers.
create table config_versions (
    id           integer generated always as identity primary key,
    kind         text not null check (kind in ('economy', 'cards')),
    version      integer not null,
    body         jsonb not null,
    status       text not null check (status in ('draft', 'published', 'old')),
    note         text not null default '',
    created_by   text not null,
    created_at   timestamptz not null default now(),
    published_at timestamptz,
    unique (kind, version)
);
create unique index config_one_published on config_versions (kind) where status = 'published';

-- What one admin asks and an owner allows.
create table approvals (
    id           bigint generated always as identity primary key,
    admin_id     integer not null references admins (id),
    admin_name   text not null,
    action       text not null,
    target       text not null,
    target_label text not null,
    reason       text not null,
    body         jsonb not null,
    status       text not null default 'waiting' check (status in ('waiting', 'done', 'refused')),
    decided_by   text,
    created_at   timestamptz not null default now(),
    decided_at   timestamptz
);
