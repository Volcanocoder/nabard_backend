// پیوند بازی با سرور: دارایی، عددها، کارت‌ها، نبرد با رایانه، خرید و پیام‌ها.
// وقتی کلید «اقتصاد سرور» در پنل روشن است، سرور صاحب دارایی است و Meta.P فقط رونوشتی برای نمایش است.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace Nabard
{
    public static class Link
    {
        const string OWNED = "nabard_eco", RULES = "nabard_rules", CARDS = "nabard_cards", RESULT = "nabard_solo_result", RECEIPTS = "nabard_receipts";
        const string NoNet = "برای این کار اینترنت لازم است";

        public static readonly Api Net = new Api { Base = () => HttpUrl, Token = () => PlayerPrefs.GetString("nabard_token", "") };
        /// <summary>The server owns the belongings, also while the phone is offline: nothing may then be changed here.</summary>
        public static bool Owned { get => PlayerPrefs.GetInt(OWNED, 0) == 1; private set { PlayerPrefs.SetInt(OWNED, value ? 1 : 0); PlayerPrefs.Save(); } }
        /// <summary>Owned, and the belongings have been read since the game opened.</summary>
        public static bool On { get; private set; }
        /// <summary>What /v1/me/start said: id, events, products, features.</summary>
        public static Json Start { get; private set; } = Json.Read(null);
        public static Json Me { get; private set; } = Json.Read(null);
        public static int Unread;
        public static Action<string> Say = _ => { };
        /// <summary>Something on the screen may be old now.</summary>
        public static Action Changed = () => { };
        /// <summary>Called after each successful start.</summary>
        public static Action Opened = () => { };
        public static Action<List<CardDef>> UseCards = _ => { };
        public static List<CardDef> BuiltIn = new List<CardDef>();
        static List<CardDef> live; static int cardsVersion;
        public static string Store = "bazaar"; public static int Version = 1;
        /// <summary>The phone's model: when a battle differs from the server's, the panel shows on which phones.</summary>
        public static string Device = "";

        static string HttpUrl { get { var u = GameRoot.ServerUrl; if (u.EndsWith("/ws")) u = u.Substring(0, u.Length - 3); return u.StartsWith("ws") ? "http" + u.Substring(2) : u; } }
        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);

        /// <summary>The first message of every WebSocket connection.</summary>
        public static string Hello() => "{\"t\":\"hello\",\"token\":" + Json.Quote(PlayerPrefs.GetString("nabard_token", "")) + ",\"name\":" + Json.Quote(Meta.P.name ?? "پهلوان") + ",\"store\":" + Json.Quote(Store) + ",\"version\":" + Version + ",\"cards\":" + cardsVersion + ",\"device\":" + Json.Quote(Device) + "}";
        public static int CardsVersion => cardsVersion;
        /// <summary>The card table of a battle: 0 is the one inside the game.</summary>
        public static List<CardDef> CardsFor(int version) => version != 0 && version == cardsVersion && live != null ? live : BuiltIn;

        // ---------------- شروع
        static bool beginning, busy; static float again = 60;
        /// <summary>At the start of the game: the numbers of last time, until the server answers.</summary>
        public static void Restore()
        {
            if (!Owned) return;
            TakeRules(Json.Read(PlayerPrefs.GetString(RULES, ""))["economy"]);
            TakeCards(Json.Read(PlayerPrefs.GetString(CARDS, "")));
        }
        public static void Tick(float dt)
        {
            Net.Pump();
            again -= dt; if (again <= 0) { again = 60; if (Start.IsNull || Owned && !On) Begin(); }
            if (On && (deckT -= dt) <= 0) { deckT = 2; if (!busy) PushDeck(null, quiet: true); }
        }
        public static void Begin()
        {
            if (beginning || PlayerPrefs.GetString("nabard_token", "") == "") return; beginning = true; again = 60;
            Net.Get("/v1/me/start?store=" + Store + "&version=" + Version + "&device=" + Uri.EscapeDataString(Device), a =>
            {
                if (!a.Ok) { beginning = false; if (a.Code == "SUSPENDED") Say(a.Message); return; }
                Start = a.Body; Unread = Start["unread"].Int;
                if (!Start["features"]["serverEconomy"].Yes) { beginning = false; Owned = false; On = false; Changed(); Opened(); return; }
                Rules(() => Cards(() => { SendResult(null); SendReceipts(); Look(ok => { beginning = false; if (ok) Opened(); }); }));
            });
        }
        static void Rules(Action then)
        {
            int want = Start["rules"]["economy"].Int; var kept = Json.Read(PlayerPrefs.GetString(RULES, ""));
            if (!kept.IsNull && kept["version"].Int == want) { TakeRules(kept["economy"]); then(); return; }
            Net.Get("/v1/rules/economy", a => { if (!a.Ok) { beginning = false; return; } PlayerPrefs.SetString(RULES, a.Raw); TakeRules(a.Body["economy"]); then(); });
        }
        static void Cards(Action then)
        {
            int want = Start["rules"]["cards"].Int; string core = Start["rules"]["core"].Text; var kept = Json.Read(PlayerPrefs.GetString(CARDS, ""));
            if (want == 0) { PlayerPrefs.DeleteKey(CARDS); if (cardsVersion != 0) { cardsVersion = 0; live = null; UseCards(BuiltIn); } then(); return; }
            if (kept["core"].Text == core) { if (cardsVersion != want) TakeCards(kept); then(); return; }
            Net.Get("/v1/rules/cards", a => { if (!a.Ok) { beginning = false; return; } PlayerPrefs.SetString(CARDS, a.Raw); TakeCards(a.Body); then(); });
        }
        /// <summary>Reads everything the player owns.</summary>
        public static void Look(Action<bool> then = null) => Net.Get("/v1/me", a => { if (a.Ok) { Owned = true; On = true; Take(a.Body); Changed(); } else Failed(a, quiet: true); then?.Invoke(a.Ok); });

        static void Failed(Answer a, bool quiet = false)
        {
            // پاسخ نرسید: شاید کار انجام شده باشد، پس پیش از کار بعدی دارایی دوباره خوانده می‌شود
            if (a.Lost) { On = false; again = 5; if (!quiet) Say("اینترنت قطع شد؛ کمی بعد دوباره تلاش کن"); return; }
            if (a.Code == "ECONOMY_OFF") Begin();
            if (!quiet) Say(a.Message != "" ? a.Message : "انجام نشد؛ دوباره تلاش کن");
        }

        // ---------------- کارهایی که دارایی را عوض می‌کنند
        /// <summary>One change at a time. "then" gets the result, after the new belongings are in place.</summary>
        public static void Do(string path, Action<Json> then, string body = null, string method = "POST")
        {
            if (!On) { Say(NoNet); Begin(); return; }
            if (busy) return; busy = true;
            Net.Post("/v1/me" + path, body, a =>
            {
                busy = false; if (!a.Ok) { Failed(a); return; }
                if (!a.Body["me"].IsNull) Take(a.Body["me"]);
                then?.Invoke(a.Body["result"].IsNull ? a.Body : a.Body["result"]);
            }, null, method);
        }

        static float deckT = 2; static string sentDeck;
        static string DeckBody => "{\"cards\":" + Json.List(Meta.P.deck) + ",\"tower\":" + Meta.P.towerT + "}";
        /// <summary>The deck is built on the phone; the server gets it once it has eight cards.</summary>
        static void PushDeck(Action then, bool quiet = false)
        {
            string body = DeckBody, mark = Meta.P.dk + body;
            if (mark == sentDeck || Meta.P.deck.Count != 8) { then?.Invoke(); return; }
            Net.Post("/v1/me/decks/" + Meta.P.dk, body, a =>
            {
                if (a.Ok) { sentDeck = mark; then?.Invoke(); return; }
                if (quiet && !a.Lost) sentDeck = null; Failed(a, quiet); if (!quiet) busy = false; if (quiet) deckT = 30;
            }, null, "PUT");
        }

        // ---------------- نبرد با رایانه: حریف و بذر از سرور، حرکت‌ها از گوشی، و سرور دوباره بازی می‌کند
        public sealed class Fight { public string Id, Mode; public int Cards; public BattleConfig Setup; public List<string> Pool; public List<int> Picks; }

        /// <summary>Mode: "" , "two", "league" or the id of a challenge.</summary>
        public static void StartFight(string mode, Action<Fight> then)
        {
            if (!On) { Say(NoNet); Begin(); return; }
            if (busy) return; busy = true;
            SendResult(sent =>
            {
                if (!sent) { busy = false; Say(NoNet); return; }
                PushDeck(() => Net.Post("/v1/me/solo", "{\"cards\":" + cardsVersion + ",\"mode\":" + Json.Quote(mode) + "}", a =>
                {
                    busy = false; if (!a.Ok) { Failed(a); return; }
                    then(new Fight { Id = a.Body["id"].Text, Mode = mode, Cards = a.Body["cards"].Int, Setup = Config(a.Body["setup"]), Pool = a.Body["setup"]["draft"].IsNull ? null : a.Body["setup"]["draft"].Texts });
                }));
            });
        }
        static BattleConfig Config(Json s)
        {
            Dictionary<string, int> D(string k) => s[k].Pairs.ToDictionary(p => p.Key, p => p.Value.Int);
            return new BattleConfig
            {
                deck0 = s["deck0"].Texts, deck1 = s["deck1"].Texts, level0 = s["level0"].Int, level1 = s["level1"].Int, seed = s["seed"].Int, tower0 = s["tower0"].Int, tower1 = s["tower1"].Int,
                lv0 = D("lv0"), arm0 = D("arm0"), pw0 = D("pw0"), evo0 = new HashSet<string>(s["evo0"].Texts), elixirMul = s["elixirMul"].Float, startElixir = s["startElixir"].Float,
                sudden = s["sudden"].Yes, rage = s["rage"].Yes, two = s["two"].Yes, mate0 = s["mate0"].IsNull ? null : s["mate0"].Texts, mate1 = s["mate1"].IsNull ? null : s["mate1"].Texts
            };
        }
        /// <summary>Kept on the phone until the server has it, so a lost connection or a closed game loses no result.</summary>
        public static void EndFight(Fight f, Battle b, bool gaveUp, Action<Meta.Settle, int, string> then)
        {
            var s = new StringBuilder("{\"winner\":" + b.winner + (gaveUp ? ",\"gaveUp\":" + b.ticks : "") + (f.Picks != null ? ",\"picks\":[" + string.Join(",", f.Picks) + "]" : "") + ",\"moves\":["); bool first = true;
            foreach (var m in b.log) if (m.t == 0) { s.Append(first ? "" : ",").Append("{\"k\":" + m.k + ",\"i\":" + m.i + ",\"x\":" + F(m.x) + ",\"y\":" + F(m.y) + "}"); first = false; }
            PlayerPrefs.SetString(RESULT, f.Id + "|" + s.Append("]}")); PlayerPrefs.Save();
            SendResult(sent => { if (!sent) then(null, b.winner, "اینترنت قطع است؛ نتیجه با وصل شدن ثبت می‌شود"); }, a =>
            {
                if (!a.Ok) { then(null, b.winner, a.Message); return; }
                var r = a.Body["result"]; Json w = r["reward"], z = r["prize"];
                string extra = r["winner"].Int != b.winner ? "نتیجه‌ی سرور ملاک است" : z["gold"].Int + z["gems"].Int > 0 ? "جایزه‌ی چالش: " + Words(z) : null;
                then(new Meta.Settle { gold = w["gold"].Int + z["gold"].Int, tro = r["trophies"].Int, xp = r["xp"].Int, chest = w["chest"].IsNull ? -1 : w["chest"].Int }, r["winner"].Int, extra);
            });
        }
        /// <summary>True: nothing waits any more.</summary>
        static void SendResult(Action<bool> then, Action<Answer> answered = null)
        {
            string kept = PlayerPrefs.GetString(RESULT, ""); int cut = kept.IndexOf('|');
            if (cut < 0) { then?.Invoke(true); return; }
            Net.Post("/v1/me/solo/" + kept.Substring(0, cut), kept.Substring(cut + 1), a =>
            {
                if (a.Lost || a.Status == 401 || a.Status == 429) { if (a.Lost) { On = false; again = 5; } then?.Invoke(false); return; }
                if (PlayerPrefs.GetString(RESULT, "") == kept) { PlayerPrefs.DeleteKey(RESULT); PlayerPrefs.Save(); }     // کاری که سرور رد کرد دوباره فرستاده نمی‌شود
                if (a.Ok && On) { Take(a.Body["me"]); Changed(); }
                answered?.Invoke(a); then?.Invoke(true);
            });
        }

        // ---------------- خرید با پول واقعی. افزونه‌ی فروشگاه این دو را پر می‌کند؛ تا آن وقت فروشگاه پولی پنهان است
        /// <summary>Opens the store's own page: product, payload (must be stored with the purchase), and then the token or an error.</summary>
        public static Action<string, string, Action<string, string>> Pay;
        /// <summary>Tells the store that a purchase was handed over, so it can be bought again.</summary>
        public static Action<string> Consume = _ => { };
        public static void Buy(string sku)
        {
            if (!On || Pay == null) { Say(NoNet); return; }
            Pay(sku, Start["id"].Text, (token, error) =>
            {
                if (string.IsNullOrEmpty(token)) { Say(error ?? "خرید انجام نشد"); return; }
                AddReceipt(sku, token);
            });
        }
        /// <summary>Also for purchases that the store's plugin finds unconsumed when the game opens.</summary>
        public static void AddReceipt(string sku, string token)
        {
            var all = Receipts(); string line = Store + "|" + sku + "|" + token; if (!all.Contains(line)) all.Add(line);
            PlayerPrefs.SetString(RECEIPTS, string.Join("\n", all)); PlayerPrefs.Save(); if (On) SendReceipts();
        }
        static List<string> Receipts() => PlayerPrefs.GetString(RECEIPTS, "").Split('\n').Where(l => l.Split('|').Length == 3).ToList();
        static void SendReceipts()
        {
            foreach (var line in Receipts())
            {
                var p = line.Split('|');
                Net.Post("/v1/me/purchases", "{\"store\":" + Json.Quote(p[0]) + ",\"sku\":" + Json.Quote(p[1]) + ",\"token\":" + Json.Quote(p[2]) + "}", a =>
                {
                    string status = a.Body["status"].Text;
                    if (!a.Ok || status == "pending") { Say(a.Ok ? "پرداخت در حال بررسی است؛ جایزه‌اش خودش می‌رسد" : a.Message != "" ? a.Message : "رسید خرید نگه داشته شد و دوباره فرستاده می‌شود"); if (a.Code != "RECEIPT_USED") return; }
                    PlayerPrefs.SetString(RECEIPTS, string.Join("\n", Receipts().Where(l => l != line))); PlayerPrefs.Save();
                    if (status != "granted") { if (a.Ok) Say("فروشگاه این پرداخت را تأیید نکرد"); return; }
                    Consume(p[2]); Say("خرید رسید: " + Words(a.Body["grants"])); Look();
                });
            }
        }

        // ---------------- رونوشت سرور در Meta
        static bool Has(Json j) => !j.IsNull;
        public static string Words(Json r)
        {
            var l = new List<string>();
            if (r["gold"].Int > 0) l.Add(Fa.N(r["gold"].Int) + " زر"); if (r["gems"].Int > 0) l.Add(Fa.N(r["gems"].Int) + " گوهر"); if (r["steel"].Int > 0) l.Add(Fa.N(r["steel"].Int) + " پولاد");
            if (Has(r["chest"])) l.Add("صندوق " + Meta.CH_N[Math.Max(0, Math.Min(4, r["chest"].Int))]);
            foreach (var c in r["cards"].Pairs) l.Add(Fa.N(c.Value.Int) + " قطعه‌ی " + (BuiltIn.FirstOrDefault(x => x.id == c.Key)?.name ?? c.Key));
            return l.Count == 0 ? "—" : string.Join("، ", l);
        }
        static Reward One(Json r) => new Reward { gold = r["gold"].Int, gems = r["gems"].Int, steel = r["steel"].Int, chest = Has(r["chest"]) ? r["chest"].Int : -1 };

        static void Take(Json m)
        {
            if (m["cards"].Count == 0) return;
            Me = m; var P = Meta.P;
            if (m["now"].Time > 0) Meta.Skew = m["now"].Time - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            P.gold = m["gold"].Int; P.gems = m["gems"].Int; P.steel = m["steel"].Int; P.xp = m["xp"].Int; P.tro = m["trophies"].Int;
            P.evo.Clear(); P.mcId.Clear(); P.mcN.Clear(); P.mcT.Clear();
            foreach (var c in m["cards"])
            {
                string id = c["id"].Text; P.SetLV(id, c["level"].Int); P.SetAR(id, c["armor"].Int); P.SetPW(id, c["power"].Int); P.AddShards(id, c["shards"].Int - P.Shards(id));
                if (c["evolved"].Yes) P.evo.Add(id); if (c["used"].Int > 0) { P.MastAdd(id, c["used"].Int); P.MastSetT(id, c["mastery"].Int); }
            }
            while (P.chests.Count < 4) P.chests.Add(new Chest());
            for (int i = 0; i < 4; i++) { var c = m["chests"][i]; P.chests[i].t = c.IsNull ? -1 : c["type"].Int; P.chests[i].s = c.IsNull ? -1 : c["startedAt"].Time; }
            P.ms.Clear();
            foreach (var x in m["missions"])
            {
                var r = One(x["reward"]); int rt = r.gold > 0 ? 0 : r.gems > 0 ? 1 : r.steel > 0 ? 2 : 3;
                P.ms.Add(new Mission { k = x["kind"].Text, n = x["count"].Int, start = 0, rt = rt, ra = rt == 0 ? r.gold : rt == 1 ? r.gems : rt == 2 ? r.steel : Math.Max(0, r.chest), tier = Math.Min(5, 1 + m["level"].Int / 4) });
                P.SetQT(x["kind"].Text, x["done"].Int);
            }
            GiftReady = m["gift"]["ready"].Yes; P.giftN = m["gift"]["day"].Int - 1;
            P.khan = m["quest"]["step"].Int; P.road.Clear(); for (int i = 0; i < m["road"].Count; i++) if (m["road"][i]["taken"].Yes) P.road.Add(i);
            P.passId = m["pass"]["season"].Text; P.passC = m["pass"]["crowns"].Int; P.passGot = m["pass"]["taken"].Int;
            var l = m["league"]; P.rseason = l["season"].Text; P.rl = l["level"].Int; P.rs = l["step"].Int; P.rm = l["boost"].Int; P.rbest = l["best"].Int;
            var h = m["challenge"]; P.chId = h["id"].Text; P.chW = h["wins"].Int; P.chL = h["losses"].Int;
            var s = m["stats"]; P.st.battles = s["battles"].Int; P.st.wins = s["wins"].Int; P.st.losses = s["losses"].Int; P.st.crowns = s["crowns"].Int; P.st.best = s["best"].Int;
            Deals = m["deals"].Select(d => (d["card"].Text, d["shards"].Int, d["gold"].Int)).ToList(); P.dealGot = m["deals"].Select((d, i) => (d, i)).Where(x => x.d["taken"].Yes).Select(x => x.i).ToList();
            Challenges = h["open"].Texts; ChallengeEnds = h["until"].Time;
            Meta.Save();
        }
        public static bool GiftReady; public static List<(string card, int n, int price)> Deals = new List<(string, int, int)>(); public static List<string> Challenges = new List<string>(); public static long ChallengeEnds;

        static void Copy(int[] to, Json from, int at = 0) { for (int i = 0; i < from.Count && at + i < to.Length; i++) to[at + i] = from[i].Int; }
        static void TakeRules(Json e)
        {
            if (e.IsNull) return; Json c = e["cards"], s = e["shop"];
            Copy(Meta.ARN_T, e["arenas"]); Meta.MAXLV = c["maxLevel"].Int; Meta.NEED0 = c["shardBase"].Number; Meta.NEEDX = c["shardGrowth"].Number; Meta.GOLDPER = c["goldPerShard"].Int; Copy(Meta.STARTS, c["startLevels"]);
            Copy(Meta.ARM_NEED, c["armorLevels"], 1); Copy(Meta.ARM_COST, c["armorSteel"], 1); Copy(Meta.PW_NEED, c["powerLevels"], 1); Copy(Meta.PW_COST, c["powerGems"], 1);
            Meta.EVO_LV = c["evolveLevel"].Int; Meta.EVO_GOLD = c["evolveGold"].Int; Meta.EVO_GEMS = c["evolveGems"].Int; Copy(Meta.MAST_N, c["masteryUses"]); Copy(Meta.MAST_G, c["masteryGold"]);
            for (int i = 0; i < 5 && i < e["chests"].Count; i++) { var k = e["chests"][i]; Meta.CH_N[i] = k["name"].Text; Meta.CH_P[i] = k["gems"].Int; Meta.CH_D[i] = k["minutes"].Int; }
            Meta.PERGEM = Math.Max(1, e["minutesPerGem"].Int);
            Meta.SHOP_G = s["gold"].Select(o => (o["amount"].Int, o["price"].Int)).ToArray(); Meta.SHOP_S = s["steel"].Select(o => (o["amount"].Int, o["price"].Int)).ToArray();
            Meta.GIFTS = e["dailyGifts"].Select(One).ToArray();
            for (int i = 0; i < 7 && i < e["quest"].Count; i++) Meta.KH[i] = (e["quest"][i]["count"].Int, One(e["quest"][i]["reward"]));
            Meta.PASS_N = e["pass"]["steps"].Int; Meta.PASS_STEP = Math.Max(1, e["pass"]["crownsPerStep"].Int); Copy(Meta.RK_NEED, e["league"]["steps"]); Meta.RK_TRO = e["league"]["trophies"].Int;
            Meta.InitStart(BuiltIn);
        }
        static void TakeCards(Json j)
        {
            var all = j["cards"].Select(c => new CardDef
            {
                id = c["id"].Text, name = c["name"].Text, type = c["type"].Text, rarity = c["rarity"].Text, role = c["role"].Text, note = c["note"].Text, targets = c["targets"].Text, cost = c["cost"].Int, count = c["count"].Int, arena = c["arena"].Int,
                hp = c["hp"].Float, dmg = c["dmg"].Float, hit = c["hit"].Float, speed = c["speed"].Float, range = c["range"].Float, fly = c["fly"].Yes
            }).ToList();
            if (all.Count != BuiltIn.Count || all.Any(c => BuiltIn.All(b => b.id != c.id))) return;      // ذخیره‌ی خراب یا نسخه‌ی دیگر بازی: کارت‌های خود بازی می‌ماند
            live = all; cardsVersion = j["version"].Int; UseCards(all);
        }

        /// <summary>Another account is on this phone now.</summary>
        public static void Forget() { On = false; sentDeck = null; Start = Json.Read(null); PlayerPrefs.DeleteKey(RESULT); }

        /// <summary>Which store installed the game, and its version number. Everywhere else the values of services.json stay.</summary>
        public static void FindStore()
        {
            Device = SystemInfo.deviceModel ?? "";
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var up = new AndroidJavaClass("com.unity3d.player.UnityPlayer")) using (var a = up.GetStatic<AndroidJavaObject>("currentActivity")) using (var pm = a.Call<AndroidJavaObject>("getPackageManager"))
                {
                    using (var i = pm.Call<AndroidJavaObject>("getPackageInfo", Application.identifier, 0)) Version = Math.Max(1, i.Get<int>("versionCode"));
                    string by = pm.Call<string>("getInstallerPackageName", Application.identifier); if (by == "ir.mservices.market") Store = "myket"; else if (by == "com.farsitel.bazaar") Store = "bazaar";
                }
            }
            catch (Exception e) { Debug.LogWarning("store " + e.Message); }
#endif
        }
    }
}
