using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Nabard.Data;
using Nabard.Shared;
using Npgsql;
using QRCoder;

namespace Nabard.Admin;

/// <summary>What an admin may do. The server checks it on every call; the panel only hides buttons.</summary>
public static class Roles
{
    public const string Owner = "owner", Operator = "operator", Support = "support", Finance = "finance";
    /// <summary>Gift: give to a player, within the role's daily limit. Content: messages, events, ads, drafts. Publish: what reaches everybody's money. Sales: products and purchases.</summary>
    public const string Moderate = "moderate", Live = "live", Audit = "audit", Team = "team", Gift = "gift", Content = "content", Publish = "publish", Sales = "sales";
    public static readonly string[] All = [Owner, Operator, Support, Finance];
    public static string[] May(string role) => role switch
    {
        Owner => [Moderate, Live, Audit, Team, Gift, Content, Publish, Sales],
        Operator => [Moderate, Live, Audit, Gift, Content],
        Support => [Moderate, Gift],
        Finance => [Sales],
        _ => []
    };
}

/// <summary>Step: what is still missing before the panel opens: password, enroll, code, or done.</summary>
public sealed record Me(int Id, string Username, string Name, string Role, string Step, string[] May)
{
    internal string Ip { get; init; } = "";
    internal byte[] TokenHash { get; init; } = [];
}

public sealed record Enrollment(string Svg, string Key);

/// <summary>Sign-in: password, then a code from the phone. The browser only holds a random token in a cookie that scripts cannot read.</summary>
public sealed class Sessions(NpgsqlDataSource db, IDataProtectionProvider protection, TimeProvider clock)
{
    public const string Cookie = "__Host-panel";
    private const string TooMany = "تلاش ناموفق زیاد بود. ۱۵ دقیقه‌ی دیگر دوباره بیا.";
    private readonly IDataProtector _secrets = protection.CreateProtector("admin totp");

    // ---- step 1: the password

    public async Task<Me> SignIn(HttpContext http, string username, string password)
    {
        username = username.Trim().ToLowerInvariant();
        if (username.Length is 0 or > 40 || password.Length is 0 or > 200) throw Wrong();
        var ip = Ip(http);
        await using var c = await db.OpenConnectionAsync();
        await StopGuessing(c, username, ip);
        var admin = await c.One("select id, password_hash, disabled from admins where username = $1", r => new { Id = r.GetInt32(0), Hash = r.GetString(1), Off = r.GetBoolean(2) }, username);
        if (!Passwords.Verify(password, admin?.Hash) || admin!.Off)
        {
            await Failed(c, username, ip);
            throw Wrong();
        }
        await c.Run("delete from admin_sessions where last_seen_at < now() - interval '2 hours' or created_at < now() - interval '12 hours'");
        await c.Run("delete from login_failures where at < now() - interval '1 day'");
        await NewToken(c, http, admin.Id, ip, complete: false);
        return (await Read(c, http.Items[Cookie] as string, ip))!;
    }

    private static Refused Wrong() => new(StatusCodes.Status401Unauthorized, "WRONG_LOGIN", "نام کاربری یا رمز درست نیست.");

    private static async Task StopGuessing(NpgsqlConnection c, string username, string ip)
    {
        var n = await c.One("""
            select count(*) filter (where username = $1 and ip = $2)::int, count(*) filter (where username = $1)::int, count(*) filter (where ip = $2)::int
            from login_failures where at > now() - interval '15 minutes'
            """, r => new { Pair = r.GetInt32(0), User = r.GetInt32(1), Ip = r.GetInt32(2) }, username, ip);
        if (n!.Pair >= 5 || n.User >= 20 || n.Ip >= 20) throw new Refused(StatusCodes.Status429TooManyRequests, "TOO_MANY_TRIES", TooMany);
    }

    private static Task Failed(NpgsqlConnection c, string username, string ip) =>
        c.Run("insert into login_failures (username, ip) values ($1, $2)", username, ip);

    // ---- step 2: a password only this admin knows

    public Task<Me> ChangePassword(HttpContext http, Me me, string current, string next) => db.InTransaction(async c =>
    {
        await StopGuessing(c, me.Username, me.Ip);
        var hash = (await c.One("select password_hash from admins where id = $1 for update", r => r.GetString(0), me.Id))!;
        if (!Passwords.Verify(current, hash))
        {
            await using (var other = await db.OpenConnectionAsync()) await Failed(other, me.Username, me.Ip);   // kept although this transaction is not
            throw Refused.Bad("رمز فعلی درست نیست.");
        }
        if (next.Length < Passwords.MinLength || next.Length > 200) throw Refused.Bad("رمز تازه باید دست‌کم ۱۲ حرف باشد.");
        if (next == current || next.Contains(me.Username, StringComparison.OrdinalIgnoreCase) || next.Distinct().Count() < 6)
            throw Refused.Bad("این رمز آسان حدس زده می‌شود. رمز دیگری بنویس.");
        await c.Run("update admins set password_hash = $2, must_change = false where id = $1", me.Id, Passwords.Hash(next));
        await c.Run("delete from admin_sessions where admin_id = $1", me.Id);              // every other device signs in again
        await NewToken(c, http, me.Id, me.Ip, complete: me.Step == "done");
        return (await Read(c, http.Items[Cookie] as string, me.Ip))!;
    });

    // ---- step 3: the code app

    public async Task<Enrollment> Enroll(Me me)
    {
        if (me.Step != "enroll") throw Refused.Bad("ورود دومرحله‌ای قبلاً تنظیم شده است.");
        var secret = Totp.NewSecret();
        await using var c = await db.OpenConnectionAsync();
        await c.Run("update admins set totp_secret = $2 where id = $1 and not totp_confirmed", me.Id, _secrets.Protect(secret));
        var key = Totp.Base32(secret);
        using var data = QRCodeGenerator.GenerateQrCode($"otpauth://totp/Haftkhan:{Uri.EscapeDataString(me.Username)}?secret={key}&issuer=Haftkhan", QRCodeGenerator.ECCLevel.M);
        return new Enrollment(new SvgQRCode(data).GetGraphic(4, "#000000", "#ffffff"), key);
    }

    public async Task<Me> Confirm(HttpContext http, Me me, string code)
    {
        if (me.Step is not ("enroll" or "code")) throw Refused.Bad("اول مرحله‌ی قبل را کامل کن.");
        await using var c = await db.OpenConnectionAsync();
        await StopGuessing(c, me.Username, me.Ip);
        var stored = await c.One("select totp_secret from admins where id = $1", r => new { Secret = r.Maybe<byte[]>(0) }, me.Id);
        if (stored?.Secret is null) throw Refused.Bad("اول کد تصویری را با برنامه‌ی کدساز بخوان.");
        byte[] secret;
        try { secret = _secrets.Unprotect(stored.Secret); }
        catch (CryptographicException) { throw new Refused(StatusCodes.Status409Conflict, "KEY_LOST", "کلید سرور عوض شده است. ورود دومرحله‌ای این حساب باید دوباره تنظیم شود."); }

        var step = Totp.Match(secret, Digits(code), clock.GetUtcNow());
        // The where clause lets each code through once, even for two requests at the same moment.
        if (step is null || await c.Run("update admins set totp_last_step = $2, totp_confirmed = true, last_login_at = now() where id = $1 and totp_last_step < $2", me.Id, step.Value) == 0)
        {
            await Failed(c, me.Username, me.Ip);
            if (await c.Run("update admin_sessions set bad_codes = bad_codes + 1 where token_hash = $1 and bad_codes < 4", me.TokenHash) == 0) await SignOut(http, me);
            throw Refused.Bad("کد درست نیست. کد تازه‌ی برنامه را بنویس.");
        }
        await c.Run("delete from admin_sessions where token_hash = $1", me.TokenHash);     // a new token now that the session is worth more
        await c.Run("delete from login_failures where username = $1 and ip = $2", me.Username, me.Ip);
        await NewToken(c, http, me.Id, me.Ip, complete: true);
        return (await Read(c, http.Items[Cookie] as string, me.Ip))!;
    }

    /// <summary>People type Persian digits and spaces too.</summary>
    private static string Digits(string code) =>
        string.Concat(code.Where(char.IsDigit).Take(6).Select(ch => (char)('0' + (int)char.GetNumericValue(ch))));

    // ---- the session itself

    public async Task<Me?> Current(HttpContext http)
    {
        if (http.Request.Cookies[Cookie] is not { Length: > 20 and < 100 } token) return null;
        await using var c = await db.OpenConnectionAsync();
        return await Read(c, token, Ip(http));
    }

    public async Task SignOut(HttpContext http, Me me)
    {
        await using var c = await db.OpenConnectionAsync();
        await c.Run("delete from admin_sessions where token_hash = $1", me.TokenHash);
        http.Response.Cookies.Delete(Cookie, new CookieOptions { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict });
    }

    private static async Task<Me?> Read(NpgsqlConnection c, string? token, string ip) => token is null ? null : await c.One("""
        with s as (
            update admin_sessions set last_seen_at = now()
            where token_hash = $1 and last_seen_at > now() - interval '2 hours' and created_at > now() - interval '12 hours'
            returning admin_id, complete)
        select a.id, a.username, a.name, a.role, case when a.must_change then 'password' when not a.totp_confirmed then 'enroll' when not s.complete then 'code' else 'done' end
        from s join admins a on a.id = s.admin_id where not a.disabled
        """, r => new Me(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Roles.May(r.GetString(3))) { Ip = ip, TokenHash = Hash(token) }, Hash(token));

    private static async Task NewToken(NpgsqlConnection c, HttpContext http, int admin, string ip, bool complete)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await c.Run("insert into admin_sessions (token_hash, admin_id, complete, ip) values ($1, $2, $3, $4)", Hash(token), admin, complete, ip);
        http.Items[Cookie] = token;
        http.Response.Cookies.Append(Cookie, token, new CookieOptions { Path = "/", Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict });
    }

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));
    private static string Ip(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";
}
