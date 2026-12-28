// درخواست‌های HTTP به سرور بازی. پاسخ در صف می‌ماند تا نخ اصلی برش دارد؛ هیچ چیز از نخ دیگر به Unity دست نمی‌زند.
using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace Nabard
{
    public sealed class Answer
    {
        /// <summary>0: the server was not reached.</summary>
        public int Status; public Json Body = Json.Read(null); public string Raw = "", Code = "", Message = "";
        public bool Ok => Status >= 200 && Status < 300;
        public bool Lost => Status == 0 || Status >= 500;
    }

    public sealed class Api
    {
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        readonly ConcurrentQueue<Action> done = new ConcurrentQueue<Action>();
        public Func<string> Base, Token;

        /// <summary>Call every frame.</summary>
        public void Pump() { while (done.TryDequeue(out var a)) a(); }

        public void Get(string path, Action<Answer> then) => _ = Run("GET", path, null, null, then, 2);
        /// <summary>The key makes a repeated request harmless, so a lost answer is simply asked for again.</summary>
        public void Post(string path, string body, Action<Answer> then, string key = null, string method = "POST") => _ = Run(method, path, body ?? "{}", key ?? Guid.NewGuid().ToString("N"), then, 3);

        async Task Run(string method, string path, string body, string key, Action<Answer> then, int tries)
        {
            var a = new Answer(); string root = Base(), token = Token();
            for (int n = 0; n < tries; n++)
            {
                if (n > 0) await Task.Delay(700 * n).ConfigureAwait(false);
                a = await Once(method, root + path, body, key, token).ConfigureAwait(false);
                if (!a.Lost) break;
            }
            done.Enqueue(() => then(a));
        }

        static async Task<Answer> Once(string method, string url, string body, string key, string token)
        {
            try
            {
                using (var q = new HttpRequestMessage(new HttpMethod(method), url))
                {
                    if (!string.IsNullOrEmpty(token)) q.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                    if (key != null) q.Headers.TryAddWithoutValidation("Idempotency-Key", key);
                    if (body != null) q.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    using (var r = await Http.SendAsync(q).ConfigureAwait(false))
                    {
                        string raw = await r.Content.ReadAsStringAsync().ConfigureAwait(false); var j = Json.Read(raw); var e = j["error"];
                        return new Answer { Status = (int)r.StatusCode, Body = j, Raw = raw, Code = e["code"].Text, Message = e["message"].Text };
                    }
                }
            }
            catch (Exception) { return new Answer(); }
        }
    }
}
