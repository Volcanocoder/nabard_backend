using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Players;

namespace Nabard.Game.Host.Online;

public sealed class OnlineOptions
{
    public int ConnectionsPerAddress { get; set; } = 100;       // many phones share one address on mobile networks
    public int NewPlayersPerMinute { get; set; } = 30;          // for each address
    public int MessagesPerSecond { get; set; } = 20;
    /// <summary>This server's name when there are several, and its place in the address: /ws/{node}. Empty: the only one.</summary>
    public string Node { get; set; } = "";
    /// <summary>How long a stopping server lets its battles end.</summary>
    public int DrainSeconds { get; set; }
}

/// <summary>The game's protocol: JSON messages with a "t" field over one WebSocket at /ws. Same messages as the first server.</summary>
public sealed class GameSocket(PlayerStore players, ClanStore clans, Lobby lobby, IOptionsMonitor<OnlineOptions> options,
    LiveState live, Bank bank, Neighbours neighbours, EconomyState economy, ILogger<GameSocket> log) : IDisposable
{
    private const string HelloFirst = "ابتدا hello بفرست";
    private readonly PartitionedRateLimiter<string> _connections = PartitionedRateLimiter.Create<string, string>(a =>
        RateLimitPartition.GetConcurrencyLimiter(a, _ => new ConcurrencyLimiterOptions { PermitLimit = options.CurrentValue.ConnectionsPerAddress }));
    private readonly PartitionedRateLimiter<string> _newPlayers = PartitionedRateLimiter.Create<string, string>(a =>
        RateLimitPartition.GetFixedWindowLimiter(a, _ => new FixedWindowRateLimiterOptions { PermitLimit = options.CurrentValue.NewPlayersPerMinute, Window = TimeSpan.FromMinutes(1) }));

    public async Task Handle(HttpContext http)
    {
        if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        var address = http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        using var seat = _connections.AttemptAcquire(address);
        if (!seat.IsAcquired) { http.Response.StatusCode = StatusCodes.Status429TooManyRequests; return; }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lobby.Closing, http.RequestAborted);
        var peer = new Peer(socket, address);
        var writer = peer.WriteLoop(stop.Token);
        try { await Listen(peer, stop.Token); }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException) { }
        catch (Exception e) { log.LogError(e, "Connection of player {Player} failed", peer.Player?.Id); }
        finally
        {
            lobby.Leave(peer);
            await stop.CancelAsync();
            await writer;
        }
    }

    private async Task Listen(Peer p, CancellationToken stop)
    {
        var perSecond = options.CurrentValue.MessagesPerSecond;
        await using var budget = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            { TokenLimit = perSecond * 3, TokensPerPeriod = perSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1) });
        var ignored = 0;
        while (p.Open && await p.Read(stop) is { } bytes)
        {
            using var permit = budget.AttemptAcquire();
            if (!permit.IsAcquired) { if (++ignored > 200) return; continue; }     // a flood, not a player
            JsonDocument doc;
            try { doc = JsonDocument.Parse(bytes); } catch (JsonException) { continue; }
            using (doc)
                if (doc.RootElement.ValueKind == JsonValueKind.Object) await Answer(p, new Message(doc.RootElement));
        }
    }

    /// <summary>Reads a field, or a default when it is missing or of another kind. A strange message never breaks the connection.</summary>
    private readonly struct Message(JsonElement root)
    {
        public string Text(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        public int Int(string key, int otherwise) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : otherwise;
        public long Long(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
        public float Float(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : float.NaN;
        public List<string> Texts(string key) => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() <= 16
            ? [.. v.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!)] : [];
    }

    private async Task Answer(Peer p, Message m)
    {
        var type = m.Text("t");
        if (type == "ping") { p.Send(new { t = "pong" }); return; }
        if (type == "hello") { await Hello(p, m); return; }
        if (p.Player is not { } me) { p.Refuse(HelloFirst); return; }

        switch (type)
        {
            case "join": await Join(p, me, m); break;
            case "play": p.Room?.Play(p, m.Int("idx", -1), m.Float("x"), m.Float("y")); break;
            case "emote": p.Room?.Emote(p, m.Int("idx", -1)); break;
            case "desync": p.Room?.Differs(p, m.Int("tick", 0)); break;
            case "surrender": p.Room?.GiveUp(p, "surrender"); break;
            case "profile_put":
                var ts = m.Long("ts");
                if (await players.PutProfile(me.Id, m.Text("data"), ts) is { } bad) p.Refuse(bad);
                else p.Send(new { t = "profile_ok", ts });
                break;
            case "profile_get":
                var (data, savedAt) = await players.GetProfile(me.Id);
                p.Send(new { t = "profile", data, ts = savedAt });
                break;
            case "top":
                var (top, rank, total, mine) = await players.Top(me.Id);
                p.Send(new { t = "top", top, rank, total, mytro = mine });
                break;
            case "clan_list": p.Send(new { t = "clans", list = await clans.List() }); break;
            case "clan_info":
                var own = await clans.ClanOf(me.Id);
                p.Send(new { t = "clan", clan = own is null ? null : await clans.View(own) });
                await HandOverGifts(p);
                break;
            case "clan_create":
            {
                if (live.Rude(m.Text("name"))) { p.Refuse("این نام مناسب نیست. نام دیگری بنویس"); break; }
                var (error, clan) = await clans.Create(me.Id, m.Text("name"));
                if (error is not null) p.Refuse(error); else p.Send(new { t = "clan", clan = await clans.View(clan!) });
                break;
            }
            case "clan_join":
                if (await clans.Join(me.Id, m.Text("id")) is { } no) p.Refuse(no); else await ShowClan(m.Text("id"));
                break;
            case "clan_leave":
            {
                var clan = await clans.ClanOf(me.Id);
                if (await clans.Leave(me.Id) is { } error) { p.Refuse(error); break; }
                p.Send(new { t = "clan", clan = (object?)null });
                await ShowClan(clan!);
                break;
            }
            case "clan_chat":
            {
                if (!live.Current.Features.Chat) { p.Refuse("گفتگوی قبیله فعلاً بسته است"); break; }
                if (Environment.TickCount64 - p.LastChatAt < 800) break;
                p.LastChatAt = Environment.TickCount64;
                if (live.Rude(m.Text("text"))) { p.Refuse("لطفاً محترمانه بنویس"); break; }
                var (error, clan, said) = await clans.Say(me.Id, m.Text("text"));
                if (error is not null) p.Refuse(error);
                else if (said is not null) await ToClan(clan!, new { t = "clan_msg", said.from, said.text, said.ts, said.id, said.pid });
                break;
            }
            case "clan_req":
            {
                var (error, clan) = await clans.Ask(me.Id, m.Text("card"), m.Int("need", 10));
                if (error is not null) p.Refuse(error); else await ShowClan(clan!);
                break;
            }
            case "clan_give":
            {
                var (error, clan, given) = await clans.Give(me.Id, m.Text("req"));
                if (error is not null) { p.Refuse(error); break; }
                await bank.Donated(me.Id, given!.ToPlayer, given.Card);
                p.Send(new { t = "donated", card = given.Card, gold = 10 });
                if (lobby.Find(given.ToPlayer) is { } friend) await HandOverGifts(friend); else await neighbours.Tell("gift:" + given.ToPlayer);
                await ShowClan(clan!);
                break;
            }
        }
    }

    private async Task Hello(Peer p, Message m)
    {
        if (p.Room is not null) return;
        var token = m.Text("token");
        var name = live.Rude(m.Text("name")) ? "" : m.Text("name");
        p.Cards = m.Int("cards", 0);
        (p.Store, p.Version, p.Device) = (m.Text("store"), m.Int("version", 0), Names.Clean(m.Text("device"), 60));
        var player = await players.Enter(token, name);
        if (player is null)
        {
            using var permit = _newPlayers.AttemptAcquire(p.Address);
            if (!permit.IsAcquired) { p.Refuse("کمی بعد دوباره تلاش کن"); return; }
            (player, token) = await players.Create(name);
        }
        if (player.SuspendedUntil > DateTime.UtcNow) { p.Refuse("حساب تو فعلاً بسته است. با پشتیبانی تماس بگیر"); return; }
        if (p.Player is not null && p.Player.Id != player.Id) lobby.Leave(p);
        p.Player = player;
        lobby.Enter(p);
        p.Send(new
        {
            t = "hello", token, id = player.Id, name = player.Name, trophies = player.Trophies, wins = player.Wins, losses = player.Losses,
            clan = player.ClanId is null ? null : await clans.View(player.ClanId), core = BattleCore.Version
        });
    }

    private async Task Join(Peer p, Player me, Message m)
    {
        if (p.Room is not null) return;
        if (live.Current.Maintenance is { Active: true } pause && !live.Current.Team.Contains(me.Id)) { p.Refuse(pause.Message ?? "بازی در حال به‌روزرسانی است"); return; }
        var features = live.Current.Features;
        if (m.Text("mode") == "" ? !features.Ranked : !features.Friendly) { p.Refuse("این نبرد فعلاً بسته است. کمی بعد سر بزن"); return; }
        var deck = m.Texts("deck");
        if (deck.Count != 8 || deck.Distinct().Count() != 8 || !deck.All(BattleCore.CardIds.Contains)) { p.Refuse("دسته باید ۸ کارت متفاوت و معتبر باشد"); return; }
        if (bank.ClosedCard(deck) is { } closed) { p.Refuse(closed); return; }
        p.Player = await players.Find(me.Id) ?? me;          // the name may have changed since hello
        if (p.Player.SuspendedUntil > DateTime.UtcNow) { p.Refuse("حساب تو فعلاً بسته است. با پشتیبانی تماس بگیر"); return; }
        if (p.Version > 0 && live.Current.Stores.TryGetValue(p.Store, out var release) && UpdatePolicy.Decide(p.Version, release, DateTimeOffset.UtcNow) == UpdateStatus.Required) { p.Refuse("نسخه‌ی بازی قدیمی است. آن را به‌روز کن"); return; }
        p.Deck = deck;
        p.Level = Math.Clamp(m.Int("level", 1), 1, 16);      // the phone's word counts only until the server's economy is on
        if (bank.On)
        {
            var (problem, level) = await bank.CheckDeck(me.Id, deck);
            if (problem is not null) { p.Refuse(problem); return; }
            p.Level = level;
        }
        p.Cards = m.Int("cards", p.Cards);
        p.LiveCards = economy.Cards.Version > 0 && p.Cards == economy.Cards.Version ? economy.Cards : CardSet.BuiltIn;
        p.Moves = m.Int("moves", 0) == 1;
        if (m.Text("ticket") is { Length: > 0 } ticket && lobby.Arrive(p, ticket)) return;
        switch (m.Text("mode"))
        {
            case "friend_create": await lobby.CreateTable(p, "friendly"); break;
            case "two_create": await lobby.CreateTable(p, "coop"); break;
            case "four_create": await lobby.CreateTable(p, "four"); break;
            case "friend_join": await lobby.JoinTable(p, m.Text("code")); break;
            default: lobby.FindOpponent(p); break;
        }
    }

    internal async Task HandOverGifts(Peer p)
    {
        var gifts = await clans.TakeGifts(p.Player!.Id);
        if (gifts.Count > 0) p.Send(new { t = "gifts", gifts });
    }

    internal async Task ShowClan(string clan)
    {
        await ShowClanHere(clan);
        await neighbours.Tell("clan:" + clan);
    }
    internal async Task ShowClanHere(string clan)
    {
        if (await clans.View(clan) is { } view) await ToClanHere(clan, new { t = "clan", clan = view });
    }

    private async Task ToClan(string clan, object message)
    {
        await ToClanHere(clan, message);
        await neighbours.Tell($"say:{clan}:{JsonSerializer.Serialize(message, Peer.Json)}");
    }
    internal async Task ToClanHere(string clan, object message)
    {
        foreach (var id in await clans.MemberIds(clan)) lobby.Find(id)?.Send(message);
    }

    public void Dispose() { _connections.Dispose(); _newPlayers.Dispose(); }
}
