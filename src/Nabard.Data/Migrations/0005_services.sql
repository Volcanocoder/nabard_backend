alter table players
    add store          text,                           -- what the phone says it was installed from
    add app_version    integer,
    add source         text,                           -- campaign or friend's code, set once
    add recovery_hash  bytea,
    add recovery_until timestamptz,
    add deleted_at     timestamptz;
create index players_by_created on players (created_at);
create unique index players_by_recovery on players (recovery_hash) where recovery_hash is not null;

create table player_notes (
    id bigint generated always as identity primary key, player_id text not null references players (id) on delete cascade,
    admin_name text not null, text text not null, at timestamptz not null default now()
);
create index player_notes_by_player on player_notes (player_id, id desc);

-- ---- real money

create table products (
    sku text primary key, title text not null, description text not null default '',
    price_rial bigint not null check (price_rial > 0), grants jsonb not null,
    active boolean not null default false, starts_at timestamptz, ends_at timestamptz,
    per_player integer check (per_player > 0), position integer not null default 0
);

create table purchases (
    id            uuid primary key,
    player_id     text not null references players (id),       -- a sale stays even when the player is erased
    store         text not null check (store in ('bazaar', 'myket')),
    store_token   text not null,
    sku           text not null,
    title         text not null,
    amount_rial   bigint not null,
    grants        jsonb not null,
    status        text not null default 'pending' check (status in ('pending', 'stuck', 'granted', 'rejected', 'refunded')),
    attempts      integer not null default 0,
    next_try      timestamptz not null default now(),
    problem       text,
    store_answer  jsonb,
    store_refund  boolean not null default false,              -- the store says the money went back, we have not
    not_returned  jsonb,                                       -- what was already spent at a refund
    created_at    timestamptz not null default now(),
    granted_at    timestamptz,
    checked_at    timestamptz,
    unique (store, store_token)                                -- one receipt pays once, whoever sends it
);
create index purchases_latest on purchases (created_at desc);
create index purchases_by_player on purchases (player_id, created_at desc);
create index purchases_waiting on purchases (next_try) where status = 'pending';

-- ---- messages

create table messages (
    id         bigint generated always as identity primary key,
    title      text not null, body text not null,
    level      text not null check (level in ('normal', 'push', 'important')),
    image      text, button text, target text,
    audience   jsonb not null default '{}',
    grants     jsonb,
    status     text not null check (status in ('scheduled', 'sent', 'stopped')),
    send_at    timestamptz not null, expires_at timestamptz,
    sent_count integer not null default 0,
    created_by text not null, created_at timestamptz not null default now()
);
create index messages_waiting on messages (send_at) where status = 'scheduled';
create table message_players (
    message_id bigint not null references messages (id) on delete cascade,
    player_id  text not null references players (id) on delete cascade,
    opened_at  timestamptz, clicked_at timestamptz, claimed_at timestamptz,
    primary key (player_id, message_id)
);
create index message_players_by_message on message_players (message_id);

-- Does this player belong to the group? A missing field asks nothing.
create function in_audience(a jsonb, p players) returns boolean language sql stable as $$
    select (a->>'player' is null or p.id = a->>'player')
       and (a->>'store' is null or p.store = a->>'store')
       and (a->>'versionBelow' is null or p.app_version < (a->>'versionBelow')::int)
       and (a->>'trophiesFrom' is null or p.trophies >= (a->>'trophiesFrom')::int)
       and (a->>'trophiesTo' is null or p.trophies <= (a->>'trophiesTo')::int)
       and (a->>'awayDays' is null or p.last_seen_at < now() - (a->>'awayDays')::int * interval '1 day')
       and (a->>'activeDays' is null or p.last_seen_at > now() - (a->>'activeDays')::int * interval '1 day')
       and (a->>'buyers' is null or (a->>'buyers')::boolean = exists (select 1 from purchases b where b.player_id = p.id and b.status = 'granted'))
       and p.deleted_at is null
$$;

-- ---- help and conduct

create table tickets (
    id bigint generated always as identity primary key, player_id text not null references players (id) on delete cascade,
    topic text not null, subject text not null, purchase_id uuid references purchases (id),
    status text not null default 'open' check (status in ('open', 'answered', 'closed')), urgent boolean not null default false,
    assignee_id integer references admins (id), created_at timestamptz not null default now(), updated_at timestamptz not null default now()
);
create index tickets_waiting on tickets (urgent desc, updated_at) where status = 'open';
create index tickets_by_player on tickets (player_id, id desc);
create table ticket_messages (
    id bigint generated always as identity primary key, ticket_id bigint not null references tickets (id) on delete cascade,
    author text not null check (author in ('player', 'admin', 'note')), name text not null, text text not null, at timestamptz not null default now()
);
create index ticket_messages_by_ticket on ticket_messages (ticket_id, id);

create table reports (
    id bigint generated always as identity primary key, reporter_id text not null references players (id) on delete cascade,
    target_id text not null references players (id) on delete cascade, kind text not null check (kind in ('chat', 'name', 'cheat', 'other')),
    text text not null default '', context jsonb not null default '{}',
    status text not null default 'open' check (status in ('open', 'acted', 'dismissed')), decided_by text, decided_at timestamptz, created_at timestamptz not null default now()
);
create index reports_open on reports (id) where status = 'open';
create index reports_by_target on reports (target_id, id desc);

-- ---- advertising

create table ad_placements (
    place text primary key, title text not null, network text not null, format text not null, unit_id text not null default '',
    second_network text, second_unit_id text, active boolean not null default false,
    trophies_from integer not null default 0, hide_from_buyers boolean not null default true
);
insert into ad_placements (place, title, network, format) values
    ('menu', 'منوی اصلی', 'adivery', 'بنر ۳۲۰×۵۰'), ('clans', 'فهرست قبیله', 'adivery', 'بنر ۳۲۰×۵۰'), ('result', 'نتیجه‌ی نبرد', 'tapsell', 'بنر ۳۰۰×۲۵۰'), ('reward', 'ویدیوی جایزه‌ای', 'adivery', 'ویدیو');
create table ad_days (
    day date not null, place text not null references ad_placements (place), network text not null,
    views integer not null default 0, clicks integer not null default 0, empty integer not null default 0, revenue_rial bigint not null default 0,
    primary key (day, place, network)
);

-- ---- live events and experiments

create table events (
    id bigint generated always as identity primary key, title text not null, text text not null default '', kind text not null check (kind in ('season', 'challenge')),
    metric text not null check (metric in ('wins', 'crowns', 'battles')), goals jsonb not null, image text,
    starts_at timestamptz not null, ends_at timestamptz not null, cancelled boolean not null default false, check (ends_at > starts_at)
);
create table experiments (
    key text primary key, title text not null, variants text[] not null, share integer not null check (share between 1 and 100),
    starts_at timestamptz not null default now(), ends_at timestamptz
);
-- The same player always falls into the same place from 0 to 9999, for each key anew.
create function bucket(player text, key text) returns integer language sql immutable as $$ select (('x' || substr(md5(key || ':' || player), 1, 7))::bit(28)::int % 10000) $$;
