using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Nabard.Services;

/// <summary>Secrets of the stores. They live only in the server's environment, for example Stores__BazaarSecret.</summary>
public sealed class StoreOptions
{
    public string Package { get; set; } = "net.webano.nabardpahlevanan";
    public string BazaarSecret { get; set; } = "";
    public string BazaarUrl { get; set; } = "https://pardakht.cafebazaar.ir/devapi/v2/api/";
    public string MyketToken { get; set; } = "";
    public string MyketUrl { get; set; } = "https://developer.myket.ir/api/partners/";
}

public enum Receipt { Paid, NotPaid, Unknown }
/// <summary>Payload is what the game attached when it started the purchase: the player's code.</summary>
public sealed record ReceiptAnswer(Receipt Receipt, string? Problem = null, string? Raw = null, string? Payload = null);

/// <summary>Asks the store itself whether a receipt was paid. Anything unclear is Unknown, so a real payment is never thrown away.</summary>
public sealed class StoreClient(HttpClient http, IOptionsMonitor<StoreOptions> options)
{
    public async Task<ReceiptAnswer> Ask(string store, string sku, string token)
    {
        var o = options.CurrentValue;
        var (key, name) = store == "bazaar" ? (o.BazaarSecret, "کافه‌بازار") : (o.MyketToken, "مایکت");
        if (key.Length == 0) return new(Receipt.Unknown, $"کلید {name} روی سرور گذاشته نشده است");
        string E(string s) => Uri.EscapeDataString(s);
        using var q = store == "bazaar"
            ? new HttpRequestMessage(HttpMethod.Get, $"{o.BazaarUrl}validate/{E(o.Package)}/inapp/{E(sku)}/purchases/{E(token)}/")
            : new HttpRequestMessage(HttpMethod.Post, $"{o.MyketUrl}applications/{E(o.Package)}/purchases/products/{E(sku)}/verify") { Content = JsonContent.Create(new { tokenId = token }) };
        q.Headers.Add(store == "bazaar" ? "CAFEBAZAAR-PISHKHAN-API-SECRET" : "X-Access-Token", key);
        try
        {
            using var r = await http.SendAsync(q);
            var text = await r.Content.ReadAsStringAsync();
            JsonElement? body = null;
            try { using var d = JsonDocument.Parse(text); if (d.RootElement.ValueKind == JsonValueKind.Object) body = d.RootElement.Clone(); } catch (JsonException) { }
            var raw = body?.GetRawText() is { Length: < 4000 } t ? t : null;
            if (r.StatusCode == HttpStatusCode.NotFound && text.Contains("not_found")) return new(Receipt.NotPaid, $"{name} این خرید را نمی‌شناسد", raw);
            if (!r.IsSuccessStatusCode) return new(Receipt.Unknown, $"{name} پاسخ {(int)r.StatusCode} داد", raw);
            if (body is not { } b || !b.TryGetProperty("purchaseState", out var state) || !state.TryGetInt32(out var n)) return new(Receipt.Unknown, $"پاسخ {name} خوانده نشد", raw);
            var payload = b.TryGetProperty("developerPayload", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            return n == 0 ? new(Receipt.Paid, null, raw, payload) : new(Receipt.NotPaid, $"{name}: خرید لغو یا برگشت خورده است", raw, payload);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return new(Receipt.Unknown, $"{name} در دسترس نبود"); }
    }
}
