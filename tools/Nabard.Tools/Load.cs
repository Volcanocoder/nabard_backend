using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Nabard.Economy;

namespace Nabard.Tools;

/// <summary>
/// Many phones that really play: they queue, put cards down every few seconds and queue again. Only for a server of our own that holds no real players.
/// </summary>
internal static class Load
{
    private static readonly ConcurrentBag<double> Gaps = [], Echoes = [];
    private static int _battles, _failed, _moved, _inBattle, _refused;
    private static long _bytes;

    public static async Task<int> Run(string url, int phones, int seconds)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds + phones / 50));
        var tasks = new List<Task>();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < phones; i++)
        {
            tasks.Add(Phone(url, i, stop.Token));
            await Task.Delay(20);                       // 50 new phones a second
        }
        Console.WriteLine($"{phones} phones are in after {watch.Elapsed.TotalSeconds:F0} s");
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(10_000, stop.Token); } catch (OperationCanceledException) { }
            Console.WriteLine($"{watch.Elapsed.TotalSeconds,5:F0} s  in battle {_inBattle,5}  ended {_battles,5}  lost connections {_failed}  sent to another server {_moved}  refused {_refused}");
        }
        await Task.WhenAll(tasks);
        Console.WriteLine($"clock, time between two ticks:  {Of(Gaps)}");
        Console.WriteLine($"a card, from finger to answer:  {Of(Echoes)}");
        Console.WriteLine($"received by one phone: {_bytes / 1024.0 / phones / watch.Elapsed.TotalSeconds:F1} KB/s");
        return _failed == 0 ? 0 : 1;
    }

    private static string Of(ConcurrentBag<double> all)
    {
        var a = all.ToArray(); Array.Sort(a);
        return a.Length == 0 ? "-" : $"half under {a[a.Length / 2]:F0} ms, 95% under {a[(int)(a.Length * .95)]:F0} ms, 99% under {a[(int)(a.Length * .99)]:F0} ms, worst {a[^1]:F0} ms";
    }

    private static async Task Phone(string root, int number, CancellationToken stop)
    {
        var luck = new Random(number);
        string token = "", url = root, ticket = "";
        while (!stop.IsCancellationRequested)
        {
            using var ws = new ClientWebSocket();
            var fighting = false;
            try
            {
                await ws.ConnectAsync(new Uri(url), stop);
                Task Send(object o) => ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(o)), WebSocketMessageType.Text, true, stop);
                Task Join() { var t = ticket; ticket = ""; return Send(new { t = "join", level = 3, moves = 1, ticket = t, deck = Bank.FirstCards }); }
                await Send(new { t = "hello", token, name = "بار " + number });
                var side = 0; var last = 0L; var played = 0L; var next = 0L;
                var buffer = new byte[16384];
                while (true)
                {
                    using var whole = new MemoryStream();
                    WebSocketReceiveResult r;
                    do { r = await ws.ReceiveAsync(buffer, stop); whole.Write(buffer, 0, r.Count); } while (!r.EndOfMessage);
                    if (r.MessageType == WebSocketMessageType.Close) throw new WebSocketException("closed");
                    Interlocked.Add(ref _bytes, whole.Length);
                    using var doc = JsonDocument.Parse(whole.GetBuffer().AsMemory(0, (int)whole.Length));
                    var m = doc.RootElement; var now = Stopwatch.GetTimestamp();
                    switch (m.GetProperty("t").GetString())
                    {
                        case "hello": token = m.GetProperty("token").GetString()!; await Join(); break;
                        case "match": side = m.GetProperty("side").GetInt32(); fighting = true; Interlocked.Increment(ref _inBattle); last = 0; next = now + Stopwatch.Frequency * luck.Next(1, 6); break;
                        case "tk":
                            if (last != 0) Gaps.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                            last = now;
                            if (now > next)
                            {
                                next = now + Stopwatch.Frequency * luck.Next(2, 6); played = now;
                                await Send(new { t = "play", idx = luck.Next(4), x = 1 + luck.NextDouble() * 16, y = side == 0 ? 19 + luck.NextDouble() * 10 : 3 + luck.NextDouble() * 10 });
                            }
                            break;
                        case "play" when m.GetProperty("side").GetInt32() == side && played != 0: Echoes.Add(Stopwatch.GetElapsedTime(played, now).TotalMilliseconds); played = 0; break;
                        case "end": fighting = false; Interlocked.Decrement(ref _inBattle); if (side == 0) Interlocked.Increment(ref _battles); await Join(); break;
                        case "move": Interlocked.Increment(ref _moved); url = root.TrimEnd('/') + "/" + m.GetProperty("node").GetString(); ticket = m.GetProperty("ticket").GetString()!; goto away;
                        case "error": Interlocked.Increment(ref _refused); await Task.Delay(3000, stop); await Join(); break;
                    }
                }
                away:;
            }
            catch (Exception) when (stop.IsCancellationRequested) { return; }
            catch (Exception e) when (e is WebSocketException or IOException or HttpRequestException)
            {
                Interlocked.Increment(ref _failed); url = root;
                try { await Task.Delay(1000, stop); } catch (OperationCanceledException) { return; }
            }
            finally { if (fighting) Interlocked.Decrement(ref _inBattle); }
        }
    }
}
