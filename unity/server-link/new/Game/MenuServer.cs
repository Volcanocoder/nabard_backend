// بخش‌هایی از منو که با سرور کار می‌کنند: دارایی، پیام‌ها، پشتیبانی، رویدادها، گزارش، خرید، آپدیت و حذف حساب
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace Nabard
{
    public partial class MenuUI
    {
        void WireServer()
        {
            Link.Say = Toast;
            Link.Changed = () => { if (Showing && !modalLayer.gameObject.activeSelf && searchRt == null && guideTab == null) Refresh(); else if (Showing) TopBar(); };
            Link.Opened = () => { if (Showing && !modalLayer.gameObject.activeSelf && guideTab == null && Link.Unread > 0) Banner(); };
            ads = gameObject.AddComponent<Ads>(); ads.Strip = Strip; ads.Place = () => guideTab != null || searchRt != null || !Showing ? null : clanOpen ? "clans" : modalLayer.gameObject.activeSelf ? null : "menu";
            CheckVersion();
        }
        // جای بنر پایین صفحه؛ منو به همان اندازه بالا می‌رود تا چیزی زیر بنر نماند
        Ads ads; RectTransform strip;
        void Strip(float height, string target)
        {
            if (root == null) return; if (strip != null) { Destroy(strip.gameObject); strip = null; }
            root.offsetMin = new Vector2(root.offsetMin.x, height); if (height <= 0) return;
            strip = UIK.Rect(root.parent, "adStrip").Place(0, 0, 1, 0, 0, 0, 0, -height); UIK.Img(strip, Art.White, Art.Hex("#070F2B")).rectTransform.Fill(); if (target == null) return;
            var words = target == "shop" ? "پیشنهادهای امروز فروشگاه" : target == "clan" ? "تنها نجنگ؛ به یک قبیله بپیوند" : "رویداد تازه؛ جایزه‌ات را بگیر";
            UIK.Btn(strip, words, Art.Hex("#B8860B"), () => { ads.HouseClicked(); Go(target); }, 34).GetComponent<RectTransform>().Fill(6);
        }
        /// <summary>Not in a battle.</summary>
        bool Showing => root != null && root.gameObject.activeInHierarchy;

        // ---------- تعمیر و آپدیت: نخستین پرسش بازی از سرور
        bool closedGame, askedVersion;
        public void CheckVersion()
        {
            Link.Net.Get("/v1/app/status?store=" + Link.Store + "&versionCode=" + Link.Version, a =>
            {
                if (!a.Ok) return; Json rest = a.Body["maintenance"], up = a.Body["update"]; string status = up["status"].Text;
                if (rest["active"].Yes) { Gate("بازی در حال تعمیر است", rest["message"].Text, "دوباره ببین", CheckVersion); return; }
                if (status == "required") { Gate("نسخه‌ی تازه آمد", (up["notes"].Text + "\nبرای ادامه، بازی را به‌روز کن.").Trim(), "به‌روزرسانی", () => OpenStore(up["storeUrl"].Text)); return; }
                if (closedGame) { closedGame = false; CloseModal(); }
                if (status == "current" || status == "" || askedVersion || !Showing || Meta.Now - (long.TryParse(PlayerPrefs.GetString("nabard_update_later", "0"), out var later) ? later : 0) < 2 * 86400000L || modalLayer.gameObject.activeSelf || guideTab != null) return;
                askedVersion = true; var m = Modal("نسخه‌ی تازه آمد", false);
                Say(m, up["notes"].Text == "" ? "نسخه‌ی تازه‌ی بازی آماده است." : up["notes"].Text, 34);
                Wide(m, "به‌روزرسانی", Art.Hex("#2FA51D"), () => OpenStore(up["storeUrl"].Text)); Wide(m, "بعداً", Art.Hex("#146E82"), () => { PlayerPrefs.SetString("nabard_update_later", Meta.Now.ToString()); PlayerPrefs.Save(); CloseModal(); });
            });
        }
        void OpenStore(string url) { if (!string.IsNullOrEmpty(url)) Application.OpenURL(url); else Account.BazaarPage(); }
        // پنجره‌ای که بسته نمی‌شود
        void Gate(string title, string text, string button, Action go)
        {
            if (!Showing) return; closedGame = true; var m = Modal(title, true); var x = modalLayer.Find("head"); foreach (var b in x.GetComponentsInChildren<Button>()) b.gameObject.SetActive(false);
            Say(m, text, 38); Wide(m, button, Art.Hex("#F2B21F"), go);
        }

        // ---------- تکه‌های کوچک صفحه
        static int Lines(string s, int perLine) => (s ?? "").Split('\n').Sum(l => Mathf.Max(1, Mathf.CeilToInt(l.Length / (float)perLine)));
        void Say(RectTransform m, string text, int size, Color? c = null)
        {
            int per = Mathf.Max(20, 1700 / size); UIK.Txt(UIK.Row(m, 30 + Lines(text, per) * size * 1.7f), text, size, c ?? Color.white, TextAnchor.MiddleCenter, false, per).rectTransform.Fill(8);
        }
        void Wide(RectTransform m, string label, Color c, Action go) => UIK.Btn(UIK.Row(m, 130), label, c, go, 38).GetComponent<RectTransform>().Place(.12f, 0, .88f, 1);
        void Tap(RectTransform r, Action go) { var im = r.GetComponent<Image>(); if (im != null) im.raycastTarget = true; r.gameObject.AddComponent<Button>().onClick.AddListener(() => { Sfx.Play("click"); go(); }); }
        InputField Field(RectTransform m, string hint, int limit, bool tall = false)
        {
            var r = Card(m, tall ? 300 : 120, Art.Hex("#14224F")); var bx = UIK.Box(r, Art.Hex("#08102A"), "input"); bx.raycastTarget = true; var inp = bx.rectTransform.Place(0, 0, 1, 1, 14, 14, 14, 14);
            var f = inp.gameObject.AddComponent<InputField>(); inp.gameObject.AddComponent<FaInput>();
            var it = UIK.Txt(inp, "", 32, Color.white, TextAnchor.MiddleRight); it.rectTransform.Fill(12); it.GetComponent<Shadow>().enabled = false; f.textComponent = it; f.characterLimit = limit; f.text = "";
            var ph = UIK.Txt(inp, hint, 30, new Color(1, 1, 1, .5f), TextAnchor.MiddleRight); ph.rectTransform.Fill(12); f.placeholder = ph; return f;
        }
        static string When(long ms)
        {
            long min = Math.Max(0, (Meta.Now - ms) / 60000); return min < 1 ? "هم‌اکنون" : min < 60 ? Fa.N(min) + " دقیقه پیش" : min < 1440 ? Fa.N(min / 60) + " ساعت پیش" : Fa.N(min / 1440) + " روز پیش";
        }

        // ---------- دارایی
        void Won(Json reward) { Sfx.Play("claim"); Toast("جایزه: " + Link.Words(reward)); Refresh(); }
        void ServerClaim(string what) => Link.Do("/claim/" + what, Won);
        void ServerBuy(string kind, int index) => Link.Do("/shop/" + kind + "/" + index, r => { Refresh(); Toast("به دست آمد: " + Link.Words(r)); });
        void ServerCard(CardDef c, string what, string sound, Action after = null) => Link.Do("/cards/" + c.id + "/" + what, _ => { Sfx.Play(sound); TopBar(); CardInfo(c); after?.Invoke(); });
        void ServerChest(int slot, string how)
        {
            int type = P.chests[slot].t;
            Link.Do("/chests/" + slot + "/" + how, r =>
            {
                var got = new Meta.ChestResult { t = Mathf.Clamp(type, 0, 4), gold = r["gold"].Int, gems = r["gems"].Int, steel = r["steel"].Int };
                foreach (var c in r["cards"].Pairs) if (G.byId.TryGetValue(c.Key, out var d)) got.cards.Add((d, c.Value.Int));
                RefreshSlots(); ShowChest(got);
            });
        }

        // ---------- خرید با پول واقعی: تا افزونه‌ی فروشگاه نصب نشود پنهان است
        void Products(RectTransform content)
        {
            var list = Link.Start["products"]; if (!Link.On || Link.Pay == null || list.Count == 0) return;
            Section(content, "گنجینه", "با پول واقعی"); var g = UIK.Rect(content, "gpay"); UIK.Grid(g, 3, 320, 380);
            foreach (var p in list) { var x = p; Offer(g, x["title"].Text, Art.UI(x["grants"]["gems"].Int > 0 ? "gem" : x["grants"]["gold"].Int > 0 ? "coin" : "chest4"), Fa.N(x["priceRial"].Long / 10) + " تومان", true, () => Link.Buy(x["sku"].Text)); }
        }

        // ---------- رویدادها
        void ServerEvents(RectTransform content)
        {
            foreach (var ev in Link.Start["events"])
            {
                var e = ev; long start = e["startsAt"].Time, end = e["endsAt"].Time; int done = e["done"].Int; bool soon = start > Meta.Now, over = end < Meta.Now;
                long hours = Math.Max(1, (soon ? start - Meta.Now : end - Meta.Now) / 3600000); string left = hours >= 48 ? Fa.N(hours / 24) + " روز" : Fa.N(hours) + " ساعت";
                Section(content, e["title"].Text, over ? "تمام شد؛ جایزه‌ات را بگیر" : (soon ? "شروع تا " : "تا ") + left);
                if (e["text"].Text != "") Say(content, e["text"].Text, 28, Art.Hex("#C8D4F5"));
                for (int i = 0; i < e["goals"].Count; i++)
                {
                    int k = i; var g = e["goals"][i]; int need = Mathf.Max(1, g["count"].Int); bool taken = g["taken"].Yes, can = !taken && !soon && done >= need;
                    var r = Card(content, 130, can ? Art.Hex("#2E7D46") : Art.Hex("#14275E"));
                    UIK.Txt(r, Link.Words(g["reward"]), 30, Color.white, TextAnchor.MiddleRight, true).rectTransform.Place(.30f, .5f, 1, .96f, 0, 0, 24, 0);
                    var pb = UIK.Box(r, Art.Hex("#08102A"), "bar", true).rectTransform.Place(.30f, .14f, 1, .46f, 0, 0, 24, 0);
                    UIK.Box(pb, Art.Hex("#F4A81C"), "f", true).rectTransform.Place(0, 0, Mathf.Clamp01(done / (float)need), 1, 3, 3, 3, 3);
                    UIK.Txt(pb, Fa.N(Mathf.Min(done, need)) + " از " + Fa.N(need) + (e["metric"].Text == "wins" ? " برد آنلاین" : e["metric"].Text == "crowns" ? " تاج آنلاین" : " نبرد آنلاین"), 24, Color.white, TextAnchor.MiddleCenter, true).rectTransform.Fill();
                    if (can) UIK.Btn(r, "بگیر!", Art.Hex("#F4A81C"), () => Link.Do("/events/" + e["id"].Long + "/" + k, x => { Won(x); Link.Begin(); }), 32).GetComponent<RectTransform>().Place(.03f, .15f, .27f, .85f);
                    else UIK.Txt(r, taken ? "گرفته شد" : over ? "نرسیدی" : "در راه", 28, taken ? Art.Hex("#7FD08A") : Art.Hex("#9FB3E6"), TextAnchor.MiddleCenter, true).rectTransform.Place(.03f, .15f, .27f, .85f);
                }
            }
        }

        // ---------- صندوق پیام
        void InboxButton()
        {
            if (Link.Start.IsNull) return;
            if (Ads.VideoReady) UIK.Btn(body, "ویدیو ببین\nجایزه بگیر", Art.Hex("#2E9E4F"), () => ads.Watch(Won), 22).GetComponent<RectTransform>().Place(.02f, .625f, .245f, .685f, 0, 0, 0, 0);
            UIK.Btn(body, Link.Unread > 0 ? "پیام‌ها (" + Fa.N(Link.Unread) + ")" : "پیام‌ها", Link.Unread > 0 ? Art.Hex("#C0261A") : Art.Hex("#146E82"), Inbox, 22).GetComponent<RectTransform>().Place(.02f, .69f, .245f, .745f, 0, 0, 0, 0);
        }
        void Inbox()
        {
            Link.Net.Get("/v1/me/inbox", a =>
            {
                if (!Showing) return; if (!a.Ok) { Toast(a.Message != "" ? a.Message : "اینترنت قطع است"); return; }
                Link.Unread = a.Body["unread"].Int; var m = Modal("پیام‌ها", false); var list = a.Body["messages"];
                if (list.Count == 0) { Say(m, "هنوز پیامی نداری", 34); return; }
                foreach (var x in list)
                {
                    var msg = x; bool gift = !x["grants"].IsNull && !x["claimed"].Yes, isNew = !x["opened"].Yes; var r = Card(m, 140, isNew ? Art.Hex("#24408F") : Art.Hex("#14224F"));
                    UIK.Txt(r, x["title"].Text, 34, Color.white, TextAnchor.MiddleRight, true).rectTransform.Place(.2f, .48f, 1, 1, 0, 0, 24, 0);
                    UIK.Txt(r, When(x["at"].Time) + (isNew ? "  |  تازه" : ""), 26, Art.Hex("#9FB3E6"), TextAnchor.MiddleRight).rectTransform.Place(.2f, .06f, 1, .48f, 0, 0, 24, 0);
                    if (gift) UIK.Img(r, Art.UI("chest3")).rectTransform.Place(.03f, .1f, .19f, .9f);
                    Tap(r, () => Letter(msg));
                }
            });
        }
        // پیام مهم: یک بار، هنگام باز شدن بازی
        void Banner() => Link.Net.Get("/v1/me/inbox", a =>
        {
            if (!a.Ok || a.Body["banner"].IsNull || !Showing || modalLayer.gameObject.activeSelf || searchRt != null) return;
            foreach (var x in a.Body["messages"]) if (x["id"].Long == a.Body["banner"].Long) { Letter(x); return; }
        });
        void Letter(Json x)
        {
            string url = "/v1/me/inbox/" + x["id"].Long; if (!x["opened"].Yes) { Link.Unread = Mathf.Max(0, Link.Unread - 1); Link.Net.Post(url + "/open", null, _ => { }); }
            var m = Modal(x["title"].Text, false); var art = x["image"].IsNull ? null : Art.UI("banner_" + x["image"].Text);
            if (art != null) UIK.Img(UIK.Row(m, 620), art).rectTransform.Fill();
            Say(m, x["body"].Text, 36);
            if (!x["grants"].IsNull)
            {
                Say(m, "هدیه: " + Link.Words(x["grants"]), 38, Art.Saffron);
                if (x["claimed"].Yes) Say(m, "گرفته شد", 30, Art.Hex("#7FD08A"));
                else Wide(m, "بگیر!", Art.Hex("#2FA51D"), () => Link.Do("/inbox/" + x["id"].Long + "/claim", r => { CloseModal(); Won(r); }));
            }
            if (!x["target"].IsNull) Wide(m, x["button"].Text == "" ? "ببین" : x["button"].Text, Art.Hex("#F2B21F"), () => { Link.Net.Post(url + "/click", null, _ => { }); CloseModal(); Go(x["target"].Text); });
            AddClose(m, "بستن");
        }
        void Go(string where)
        {
            switch (where)
            {
                case "shop": Show("shop"); break;
                case "events": evTab = true; Show("quests"); break;
                case "clan": ClanScr(); break;
                case "update": Account.BazaarPage(); break;
                default: Show("home"); break;
            }
        }

        // ---------- پشتیبانی
        void Tickets()
        {
            Link.Net.Get("/v1/me/tickets", a =>
            {
                if (!Showing) return; if (!a.Ok) { Toast(a.Message != "" ? a.Message : "اینترنت قطع است"); return; }
                var m = Modal("پشتیبانی", false); Wide(m, "پیام تازه", Art.Hex("#2FA51D"), () => NewTicket(a.Body["topics"].Texts));
                if (a.Body["tickets"].Count == 0) Say(m, "سؤال یا مشکلی داری؟ بنویس، جواب همین‌جا می‌آید.", 32);
                foreach (var x in a.Body["tickets"])
                {
                    var t = x; string s = x["status"].Text; var r = Card(m, 140, s == "answered" ? Art.Hex("#1F6B3A") : Art.Hex("#14224F"));
                    UIK.Txt(r, x["subject"].Text, 34, Color.white, TextAnchor.MiddleRight, true).rectTransform.Place(0, .48f, 1, 1, 20, 0, 24, 0);
                    UIK.Txt(r, x["topic"].Text + "  |  " + (s == "answered" ? "پاسخ رسید" : s == "closed" ? "بسته شد" : "در انتظار پاسخ") + "  |  " + When(x["at"].Time), 26, Art.Hex("#C8D4F5"), TextAnchor.MiddleRight).rectTransform.Place(0, .06f, 1, .48f, 20, 0, 24, 0);
                    Tap(r, () => Thread(t));
                }
            });
        }
        void NewTicket(List<string> topics)
        {
            var m = Modal("پیام تازه", false); string topic = topics.Count > 0 ? topics[0] : ""; var g = UIK.Rect(m, "topics"); UIK.Grid(g, 3, 320, 96, 12); var all = new List<(string t, Image im)>();
            void Paint() { foreach (var x in all) x.im.color = x.t == topic ? Art.Hex("#F4A81C") : Art.Hex("#146E82"); }
            foreach (var t in topics) { string tt = t; var b = UIK.Btn(UIK.Rect(g, "t"), t, Color.white, () => { topic = tt; Paint(); }, 28); b.GetComponent<RectTransform>().Fill(); all.Add((t, b.GetComponent<Image>())); }
            Paint(); var subject = Field(m, "موضوع", 80); var text = Field(m, "شرح بده چه شد", 500, tall: true);
            Wide(m, "بفرست", Art.Hex("#2FA51D"), () => Send("/v1/me/tickets", "{\"topic\":" + Json.Quote(topic) + ",\"subject\":" + Json.Quote(subject.text) + ",\"text\":" + Json.Quote(text.text) + "}", () => { Toast("رسید. جواب همین‌جا می‌آید"); Tickets(); }));
        }
        void Thread(Json t)
        {
            var m = Modal(t["subject"].Text, false);
            foreach (var x in t["messages"]) { bool mine = x["author"].Text == "player"; Say(m, (mine ? "تو" : "پشتیبانی") + "، " + When(x["at"].Time), 24, Art.Hex("#9FB3E6")); Say(m, x["text"].Text, 32, mine ? Color.white : Art.Hex("#FFE08A")); }
            if (t["status"].Text == "closed") { AddClose(m, "بستن"); return; }
            var f = Field(m, "پاسخ تو", 500, tall: true); Wide(m, "بفرست", Art.Hex("#2FA51D"), () => Send("/v1/me/tickets/" + t["id"].Long, "{\"value\":" + Json.Quote(f.text) + "}", () => { Toast("فرستاده شد"); Tickets(); }));
        }
        bool sending;
        void Send(string path, string body, Action then) => Send(path, body, _ => { if (Showing) then(); });
        void Send(string path, string body, Action<Json> then)
        {
            if (sending) return; sending = true;
            Link.Net.Post(path, body, a => { sending = false; if (!a.Ok) { Toast(a.Message != "" ? a.Message : "اینترنت قطع است؛ دوباره بفرست"); return; } then(a.Body); });
        }

        // ---------- گزارش بازیکن: با زدن روی عضو یا پیام او در قبیله
        void ReportScr(string id, string name, long message)
        {
            var m = Modal("گزارش " + name, false); Say(m, "چه چیزی درست نیست؟ گزارش تو پنهان می‌ماند.", 32);
            foreach (var (kind, label) in new[] { ("chat", "پیام زشت یا آزاردهنده"), ("name", "نام نامناسب"), ("cheat", "تقلب در بازی"), ("other", "چیز دیگر") })
            {
                string k = kind; if (k == "chat" && message == 0) continue;
                Wide(m, label, Art.Hex("#8A2A2A"), () => Send("/v1/me/reports", "{\"target\":" + Json.Quote(id) + ",\"kind\":\"" + k + "\"" + (k == "chat" ? ",\"message\":" + message : "") + "}", () => { CloseModal(); Toast("گزارش رسید. بررسی می‌کنیم"); }));
            }
        }

        // ---------- حساب: پشتیبانی، کد بازیابی و حذف
        void AccountRows(RectTransform content)
        {
            if (Link.Start.IsNull) return;
            Section(content, "پشتیبانی و حساب", "کد بازیکن: " + Link.Start["id"].Text); var r = UIK.Row(content, 120);
            Half(r, true, "پیام به پشتیبانی", Art.Hex("#2F5FB8"), Tickets, 32); Half(r, false, "حذف حساب", Art.Hex("#7A2020"), EraseMe, 32);
        }
        void EraseMe()
        {
            string id = Link.Start["id"].Text; var m = Modal("حذف حساب", false);
            Say(m, "نام، پیشرفت، دارایی و پیام‌هایت برای همیشه پاک می‌شود و برنمی‌گردد. برای ادامه، کد بازیکن خودت را بنویس: " + id, 34); var f = Field(m, "کد بازیکن", 20);
            Wide(m, "برای همیشه حذف کن", Art.Hex("#C0261A"), () =>
            {
                if (Fa.ToLatinDigits(f.text ?? "").Trim() != id) { Toast("کد درست نیست"); return; }
                Send("/v1/me/erase", "{\"confirm\":" + Json.Quote(id) + "}", () => { NewAccount(""); G.ResetProfile(); CloseModal(); Show("home"); CloudStart(1, true); Toast("حسابت حذف شد"); });
            });
            Wide(m, "نه، نگهش دار", Art.Hex("#2FA51D"), CloseModal);
        }
        void NewAccount(string token) { PlayerPrefs.SetString("nabard_token", token); PlayerPrefs.Save(); Link.Forget(); }
        // کدی که پشتیبانی داده است؛ گوشی قبلی با آن از حساب بیرون می‌رود
        void SupportCode(string code) => Confirm("حساب این کد جای حساب این گوشی بیاید؟", () => Send("/v1/recover", "{\"value\":" + Json.Quote(code) + "}", (Json a) => { NewAccount(a["token"].Text); CloudStart(2); }));
    }
}
