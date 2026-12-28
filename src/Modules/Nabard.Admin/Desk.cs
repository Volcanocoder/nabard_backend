using System.Text.Encodings.Web;
using System.Text.Json;
using Nabard.Data;
using Nabard.Shared;
using Nabard.Economy;
using Nabard.LiveConfig;
using Nabard.Players;
using Nabard.Services;
using Npgsql;

namespace Nabard.Admin;

/// <summary>Everything an admin can change. Each change needs a reason and is written to the log in the same transaction: both happen or neither.</summary>
public sealed partial class Desk(NpgsqlDataSource db, EconomyState economy, LiveState live, Sales sales)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private Task<T> Act<T>(Me me, string action, string? reason, Func<NpgsqlConnection, Task<(string Target, string Label, object Details, T Result)>> work)
    {
        var why = Names.Clean(reason, 300);
        if (why.Length < 3) throw Refused.Bad("دلیل را بنویس.");
        return db.InTransaction(async c =>
        {
            var (target, label, details, result) = await work(c);
            await Log(c, me.Id, me.Name, action, target, label, why, details, me.Ip);
            return result;
        });
    }

    internal static Task Log(NpgsqlConnection c, int? id, string name, string action, string target, string label, string reason, object details, string ip) =>
        c.Run("insert into admin_audit (admin_id, admin_name, action, target, target_label, reason, details, ip) values ($1, $2, $3, $4, $5, $6, $7::jsonb, $8)",
            id, name, action, target, label, reason, JsonSerializer.Serialize(details, Json), ip);

    // ---- players

    /// <summary>Hours: how long from now; 0 lifts it; null means until an admin lifts it.</summary>
    public Task<bool> Limit(Me me, string id, bool suspend, int? hours, string? reason) =>
        Act(me, hours == 0 ? suspend ? "player.unsuspend" : "player.unmute" : suspend ? "player.suspend" : "player.mute", reason, async c =>
        {
            if (hours is < 0 or > 24 * 365) throw Refused.Bad("مدت باید بین یک ساعت و یک سال باشد.");
            var column = suspend ? "suspended_until" : "muted_until";
            var p = await c.One($"select name, {column} from players where id = $1 for update", r => new { Name = r.GetString(0), Until = r.Maybe<DateTime?>(1) }, id) ?? throw NoPlayer();
            DateTime? until = hours switch { 0 => null, null => new DateTime(9999, 1, 1, 0, 0, 0, DateTimeKind.Utc), _ => DateTime.UtcNow.AddHours(hours.Value) };
            await c.Run($"update players set {column} = $2{(suspend ? ", suspended_reason = $3" : "")} where id = $1", suspend ? [id, until, hours == 0 ? null : Names.Clean(reason, 300)] : [id, until]);
            if (suspend && until is not null) await c.Tell(Signals.Player(id));
            return ("player:" + id, p.Name, new { hours, before = p.Until, until }, true);
        });

    /// <summary>A name chosen here stays until it is unlocked; otherwise the phone would send the old one back.</summary>
    public Task<bool> RenamePlayer(Me me, string id, string? name, bool locked, string? reason) => Act(me, "player.rename", reason, async c =>
    {
        var clean = Names.Clean(name);
        if (clean.Length < 2) throw Refused.Bad("نام دست‌کم دو حرف است.");
        var old = await c.One("select name from players where id = $1 for update", r => r.GetString(0), id) ?? throw NoPlayer();
        await c.Run("update players set name = $2, name_locked = $3 where id = $1", id, clean, locked);
        return ("player:" + id, clean, new { before = old, after = clean, locked }, true);
    });

    private static Refused NoPlayer() => Refused.Missing("این بازیکن پیدا نشد.");

    // ---- clans

    public Task<bool> RenameClan(Me me, string id, string? name, string? reason) => Act(me, "clan.rename", reason, async c =>
    {
        var clean = Names.Clean(name);
        if (clean.Length < 2) throw Refused.Bad("نام دست‌کم دو حرف است.");
        var old = await ClanName(c, id);
        if (await c.Run("update clans set name = $2 where id = $1 and not exists (select 1 from clans where name = $2 and id <> $1)", id, clean) == 0) throw Refused.Bad("این نام گرفته شده است.");
        await c.Tell(Signals.Clan(id));
        return ("clan:" + id, clean, new { before = old, after = clean }, true);
    });

    public Task<bool> DeleteMessage(Me me, string clan, long message, string? reason) => Act(me, "clan.message.delete", reason, async c =>
    {
        var name = await ClanName(c, clan);
        var said = await c.One("delete from clan_messages where id = $1 and clan_id = $2 returning from_name, text, player_id", r => new { from = r.GetString(0), text = r.GetString(1), player = r.Maybe<string>(2) }, message, clan)
            ?? throw Refused.Missing("این پیام پیدا نشد.");
        await c.Tell(Signals.Clan(clan));
        return ("clan:" + clan, name, said, true);
    });

    public Task<bool> Disband(Me me, string id, string? reason) => Act(me, "clan.disband", reason, async c =>
    {
        var name = await ClanName(c, id);
        var members = await c.Rows("update players set clan_id = null, clan_joined_at = null where clan_id = $1 returning id", r => r.GetString(0), id);
        await c.Run("delete from clans where id = $1", id);
        foreach (var m in members) await c.Tell(Signals.OutOfClan(m));
        return ("clan:" + id, name, new { members }, true);
    });

    private static async Task<string> ClanName(NpgsqlConnection c, string id) =>
        await c.One("select name from clans where id = $1 for update", r => r.GetString(0), id) ?? throw Refused.Missing("این قبیله پیدا نشد.");

    // ---- live settings

    public Task<bool> SetMaintenance(Me me, bool active, string? message, string? reason) => Act(me, active ? "maintenance.on" : "maintenance.off", reason, async c =>
    {
        var text = Names.Clean(message, 200);
        if (active && text.Length < 5) throw Refused.Bad("پیامی را که بازیکن می‌بیند بنویس.");
        var next = new MaintenanceOptions { Active = active, Message = text };
        await LiveStore.Write(c, "maintenance", next);
        await c.Tell(Signals.LiveChanged);
        return ("live:maintenance", "حالت تعمیر", next, true);
    });

    public Task<bool> SetFeatures(Me me, FeatureOptions next, string? reason) => Act(me, "features.change", reason, async c =>
    {
        await LiveStore.Write(c, "features", next);
        await c.Tell(Signals.LiveChanged);
        return ("live:features", "کلیدهای خاموشی", next, true);
    });

    public Task<bool> SetRelease(Me me, string store, StoreRelease next, string? reason) => Act(me, "release.change", reason, async c =>
    {
        if (next.LatestVersionCode < 1 || next.MinimumVersionCode < 1) throw Refused.Bad("شماره‌ی نسخه از یک شروع می‌شود.");
        if (next.MinimumVersionCode > next.LatestVersionCode) throw Refused.Bad("کمترین نسخه‌ی مجاز نمی‌تواند از آخرین نسخه بالاتر باشد.");
        var url = string.IsNullOrWhiteSpace(next.StoreUrl) ? null : next.StoreUrl.Trim();
        if (url is not null && !(url.Length <= 300 && Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http" or "bazaar" or "myket" or "market")) throw Refused.Bad("نشانی فروشگاه درست نیست.");
        var notes = string.IsNullOrWhiteSpace(next.Notes) ? null : next.Notes.Trim();
        if (notes?.Length > 1000) throw Refused.Bad("متن تغییرات حداکثر ۱۰۰۰ حرف است.");
        var old = await c.One("select latest_version, minimum_version, required_after from store_releases where store = $1 for update",
            r => new { latest = r.GetInt32(0), minimum = r.GetInt32(1), requiredAfter = r.Maybe<DateTime?>(2) }, store) ?? throw Refused.Missing("این فروشگاه شناخته نشد.");
        await c.Run("update store_releases set latest_version = $2, minimum_version = $3, required_after = $4, store_url = $5, notes = $6 where store = $1",
            store, next.LatestVersionCode, next.MinimumVersionCode, next.RequiredAfter?.ToUniversalTime(), url, notes);
        await c.Tell(Signals.LiveChanged);
        return ("release:" + store, store, new { before = old, after = new { latest = next.LatestVersionCode, minimum = next.MinimumVersionCode, requiredAfter = next.RequiredAfter, url, notes } }, true);
    });

    // ---- admins. The new password is shown once and never stored readable.

    public Task<string> AddAdmin(Me me, string? username, string? name, string? role, string? reason) => Act(me, "admin.add", reason, async c =>
    {
        var password = Passwords.Temporary();
        var id = await Insert(c, username, name, role, password);
        return ("admin:" + id, Names.Clean(name, 40), new { username, role }, password);
    });

    internal static async Task<int> Insert(NpgsqlConnection c, string? username, string? name, string? role, string password)
    {
        username = (username ?? "").Trim().ToLowerInvariant();
        if (username.Length is < 3 or > 30 || !username.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_')) throw Refused.Bad("نام کاربری ۳ تا ۳۰ حرف انگلیسی یا رقم است.");
        var clean = Names.Clean(name, 40);
        if (clean.Length < 2) throw Refused.Bad("نام را بنویس.");
        if (!Roles.All.Contains(role)) throw Refused.Bad("نقش را انتخاب کن.");
        var made = await c.Rows("insert into admins (username, name, role, password_hash) values ($1, $2, $3, $4) on conflict do nothing returning id", r => r.GetInt32(0), username, clean, role, Passwords.Hash(password));
        return made.Count == 1 ? made[0] : throw Refused.Bad("این نام کاربری گرفته شده است.");
    }

    public Task<bool> ChangeAdmin(Me me, int id, string? role, bool disabled, string? reason) => Act(me, "admin.change", reason, async c =>
    {
        // Whoever signs in as an owner stays one, so the panel can never lose its last owner.
        if (id == me.Id) throw Refused.Bad("نقش و وضعیت خودت را نمی‌توانی عوض کنی.");
        if (!Roles.All.Contains(role)) throw Refused.Bad("نقش را انتخاب کن.");
        await c.Run("lock table admins in share row exclusive mode");
        if ((await c.Rows("select 1 from admins where id = $1 and role = 'owner' and not disabled", _ => 1, me.Id)).Count == 0) throw new Refused(403, "FORBIDDEN", "این کار در نقش تو نیست.");
        var old = await c.One("select name, role, disabled from admins where id = $1", r => new { Name = r.GetString(0), Role = r.GetString(1), Off = r.GetBoolean(2) }, id) ?? throw NoAdmin();
        await c.Run("update admins set role = $2, disabled = $3 where id = $1", id, role, disabled);
        if (disabled) await c.Run("delete from admin_sessions where admin_id = $1", id);
        return ("admin:" + id, old.Name, new { before = new { role = old.Role, disabled = old.Off }, after = new { role, disabled } }, true);
    });

    /// <summary>For a lost password or phone: a new password, and the code app is set up again.</summary>
    public Task<string> ResetAdmin(Me me, int id, string? reason) => Act(me, "admin.reset", reason, async c =>
    {
        if (id == me.Id) throw Refused.Bad("رمز خودت را از صفحه‌ی حساب عوض کن.");
        var password = Passwords.Temporary();
        var name = await Reset(c, "id", id, password) ?? throw NoAdmin();
        return ("admin:" + id, name, new { }, password);
    });

    internal static async Task<string?> Reset(NpgsqlConnection c, string key, object value, string password)
    {
        var name = await c.One($"update admins set password_hash = $2, must_change = true, totp_secret = null, totp_confirmed = false, totp_last_step = 0 where {key} = $1 returning name", r => r.GetString(0), value, Passwords.Hash(password));
        await c.Run($"delete from admin_sessions where admin_id in (select id from admins where {key} = $1)", value);
        return name;
    }

    private static Refused NoAdmin() => Refused.Missing("این ادمین پیدا نشد.");
}

/// <summary>For the server's command line: the first owner, and the way back in when an owner is locked out.</summary>
public static class AdminSetup
{
    public static Task<string> AddOwner(NpgsqlDataSource db, string username, string name) => db.InTransaction(async c =>
    {
        var password = Passwords.Temporary();
        var id = await Desk.Insert(c, username, name, Roles.Owner, password);
        await Desk.Log(c, null, "خط فرمان سرور", "admin.add", "admin:" + id, name, "ساخت سوپرادمین از خط فرمان", new { username, role = Roles.Owner }, "local");
        return password;
    });

    public static Task<string> Reset(NpgsqlDataSource db, string username) => db.InTransaction(async c =>
    {
        var password = Passwords.Temporary();
        var name = await Desk.Reset(c, "username", username.Trim().ToLowerInvariant(), password) ?? throw Refused.Missing("این ادمین پیدا نشد.");
        await c.Run("delete from login_failures where username = $1", username.Trim().ToLowerInvariant());
        await Desk.Log(c, null, "خط فرمان سرور", "admin.reset", "admin:" + username, name, "بازنشانی از خط فرمان", new { }, "local");
        return password;
    });
}
