using System.Net.WebSockets;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Channels;
using Nabard.Players;

namespace Nabard.Game.Host.Online;

/// <summary>One connected phone. Send never waits: a slow phone fills its own queue and is dropped, the others play on.</summary>
public sealed class Peer(WebSocket socket, string address)
{
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };   // never placed in HTML
    private readonly Channel<byte[]> _out = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(512) { SingleReader = true });

    public string Address { get; } = address;
    public Player? Player { get; set; }
    public List<string> Deck { get; set; } = [];
    public int Level { get; set; } = 1;
    /// <summary>The published card table this phone says it has loaded.</summary>
    public int Cards { get; set; }
    public CardSet LiveCards { get; set; } = CardSet.BuiltIn;
    /// <summary>This phone can be asked to connect to another server.</summary>
    public bool Moves { get; set; }
    public string Device { get; set; } = "";
    public string Store { get; set; } = "";
    public int Version { get; set; }
    public Room? Room { get; set; }
    public int Side { get; set; }
    public int Slot { get; set; }
    public long LastChatAt { get; set; } = -10_000;
    public string Name => Player?.Name ?? "؟";
    public bool Open => socket.State == WebSocketState.Open;

    public void Send(object message)
    {
        if (_out.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(message, Json))) return;
        if (!_out.Reader.Completion.IsCompleted && _out.Reader.Count >= 512) socket.Abort();
    }

    public void Refuse(string why) => Send(new { t = "error", msg = why });

    /// <summary>Sends what is still waiting, then ends the connection.</summary>
    public void HangUp() => _out.Writer.TryComplete();

    public async Task WriteLoop(CancellationToken stop)
    {
        try
        {
            await foreach (var bytes in _out.Reader.ReadAllAsync(stop))
                await socket.SendAsync(bytes, WebSocketMessageType.Text, true, stop);
            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, null, stop);
            await Task.Delay(2000, stop);
            socket.Abort();
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException) { socket.Abort(); }
    }

    /// <summary>The next whole message, or null when the phone is gone or sends something far too long.</summary>
    public async Task<byte[]?> Read(CancellationToken stop)
    {
        var buffer = new byte[4096];
        using var whole = new MemoryStream();
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, stop);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            whole.Write(buffer, 0, part.Count);
            if (whole.Length > 200_000) return null;      // a 60,000 letter Persian save is about 120 KB
            if (part.EndOfMessage) return whole.ToArray();
        }
    }
}
