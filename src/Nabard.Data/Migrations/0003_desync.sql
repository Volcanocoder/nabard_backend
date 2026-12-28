-- The first tick where this player's phone got another battlefield than the server. Null: never. Said by the phone, so a hint, not proof.
alter table match_players add desync_tick integer;
create index match_players_desync on match_players (match_id) where desync_tick is not null;
