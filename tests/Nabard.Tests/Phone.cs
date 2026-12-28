using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Nabard.Tests;

/// <summary>A phone for tests: sends messages and waits for the ones it expects.</summary>
internal sealed class Phone : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    public string Token { get; private set; } = "";
    public string Id { get; private set; } = "";
    public JsonElement Greeting { get; private set; }
    public bool Open => _ws.State == WebSocketState.Open;

    public static async Task<Phone> Connect(Uri url, string name = "آزمون", string token = "")
    {
        var p = new Phone();
        await p._ws.ConnectAsync(url, CancellationToken.None);
        p.Greeting = await p.Ask(new { t = "hello", name, token }, "hello");
        p.Token = p.Greeting.GetProperty("token").GetString()!;
        p.Id = p.Greeting.GetProperty("id").GetString()!;
        return p;
    }

    public Task Send(object o) => Raw(JsonSerializer.Serialize(o));
    public Task Raw(string s) => _ws.SendAsync(Encoding.UTF8.GetBytes(s), WebSocketMessageType.Text, true, CancellationToken.None);
    public async Task<JsonElement> Ask(object o, string type) { await Send(o); return await Wait(type); }

    /// <summary>The next message of this type. An error message counts as an answer too.</summary>
    public async Task<JsonElement> Wait(string type, int seconds = 10)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while (true)
        {
            var m = await Next(limit.Token);
            var t = m.GetProperty("t").GetString();
            if (t == type || t == "error") return m;
        }
    }

    /// <summary>The next message that means something: clock and hashes are passed over.</summary>
    public async Task<JsonElement> Next(int seconds)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while (true) { var m = await Next(limit.Token); if (m.GetProperty("t").GetString() is not ("tk" or "hash")) return m; }
    }

    private async Task<JsonElement> Next(CancellationToken stop)
    {
        var buffer = new byte[16384];
        using var whole = new MemoryStream();
        WebSocketReceiveResult r;
        do { r = await _ws.ReceiveAsync(buffer, stop); whole.Write(buffer, 0, r.Count); } while (!r.EndOfMessage);
        if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
        return JsonDocument.Parse(whole.ToArray()).RootElement.Clone();
    }

    public async ValueTask DisposeAsync()
    {
        try { if (Open) await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch (WebSocketException) { }
        _ws.Dispose();
    }
}
