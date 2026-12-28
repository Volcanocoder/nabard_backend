// تبلیغ: یک نوار پایین منو (جایش خالی می‌شود تا کلیک اشتباهی نشود) و ویدیوی جایزه‌ای. وسط نبرد هیچ تبلیغی نیست.
// شبکه و روشن بودن هر جایگاه از پنل می‌آید. اگر شبکه تبلیغ نداشت، بنر خودمان می‌آید.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace Nabard
{
    public interface IAdNetwork
    {
        string Name { get; }
        void ShowBanner(string unit, bool test, Action<bool> shown, Action clicked);
        void HideBanner();
        void PrepareVideo(string unit, bool test);
        bool VideoReady { get; }
        /// <summary>True only when it was watched to the end.</summary>
        void ShowVideo(Action<bool> watched);
    }

    public class Ads : MonoBehaviour
    {
        public static readonly List<IAdNetwork> Networks = new List<IAdNetwork>();
        /// <summary>services.json as it is: keys of the shops and networks.</summary>
        public static Json Keys = Json.Read(null);
        /// <summary>Runs when the keys are known. The plugged files put themselves here.</summary>
        public static Action Ready = () => { };
        /// <summary>Height of the strip in the menu's own units; the menu moves up by it.</summary>
        public Action<float, string> Strip = (h, target) => { };
        public Func<string> Place = () => null;

        string shownFor; IAdNetwork banner; float retry; readonly Dictionary<string, int[]> counts = new Dictionary<string, int[]>(); float send = 120; bool prepared;

        IEnumerator Start()
        {
            string p = System.IO.Path.Combine(Application.streamingAssetsPath, "services.json"); if (!p.Contains("://")) p = "file://" + p;
            using (var r = UnityWebRequest.Get(p)) { yield return r.SendWebRequest(); if (r.result == UnityWebRequest.Result.Success) Keys = Json.Read(r.downloadHandler.text); }
            Ready();
        }

        static Json Spot(string place) => Link.Start["ads"].FirstOrDefault(a => a["place"].Text == place) ?? Json.Read(null);
        static IAdNetwork Net(string name) => Networks.FirstOrDefault(n => n.Name == name);

        void Update()
        {
            string want = Place(); if (want != null && Spot(want).IsNull) want = want == "clans" && !Spot("menu").IsNull ? "menu" : null;
            retry -= Time.unscaledDeltaTime;
            if (want != shownFor && (want == null || retry <= 0)) { Hide(); if (want != null) Show(want); }
            if (!prepared) { var v = Spot("reward"); if (!v.IsNull && Net(v["network"].Text) is IAdNetwork n) { prepared = true; n.PrepareVideo(v["unit"].Text, v["test"].Yes); } }
            send -= Time.unscaledDeltaTime; if (send <= 0) { send = 180; Send(); }
        }

        void Hide() { banner?.HideBanner(); banner = null; shownFor = null; Strip(0, null); }
        void Show(string place)
        {
            shownFor = place; var s = Spot(place);
            Try(place, s, s["network"].Text, s["unit"].Text, () => Try(place, s, s["secondNetwork"].Text, s["secondUnit"].Text, () => { if (shownFor == place) { Hide(); retry = 90; } }));
        }
        void Try(string place, Json s, string network, string unit, Action none)
        {
            if (network == "house" && unit != "") { Count(place, network, 0); Strip(110, unit); return; }
            var n = Net(network); if (n == null) { none(); return; }
            float dp = Screen.dpi > 0 ? Screen.dpi / 160f : 2.5f, canvas = 1920f / Mathf.Max(1, Screen.height);
            banner = n; Strip(54 * dp * canvas, null);
            n.ShowBanner(unit, s["test"].Yes, ok =>
            {
                if (shownFor != place || banner != n) { if (banner != n) n.HideBanner(); return; }
                Count(place, network, ok ? 0 : 2); if (!ok) { n.HideBanner(); banner = null; Strip(0, null); none(); }
            }, () => Count(place, network, 1));
        }
        /// <summary>Our own strip was touched.</summary>
        public void HouseClicked() { if (shownFor != null) Count(shownFor, "house", 1); }

        void Count(string place, string network, int what) { string k = place + "|" + network; if (!counts.TryGetValue(k, out var c)) counts[k] = c = new int[3]; c[what]++; }
        void Send()
        {
            if (counts.Count == 0 || !Link.On && Link.Start.IsNull) return;
            var l = counts.Take(10).Select(c => { var k = c.Key.Split('|'); return "{\"place\":" + Json.Quote(k[0]) + ",\"network\":" + Json.Quote(k[1]) + ",\"views\":" + Math.Min(200, c.Value[0]) + ",\"clicks\":" + Math.Min(20, c.Value[1]) + ",\"empty\":" + Math.Min(200, c.Value[2]) + "}"; });
            Link.Net.Post("/v1/me/ads", "[" + string.Join(",", l) + "]", _ => { }); counts.Clear();
        }
        void OnApplicationPause(bool away) { if (away) Send(); }

        // ---------- ویدیوی جایزه‌ای
        public static bool VideoReady => Link.On && Link.Me["adRewardsLeft"].Int > 0 && Net(Spot("reward")["network"].Text) is IAdNetwork n && n.VideoReady;
        public void Watch(Action<Json> won)
        {
            var s = Spot("reward"); var n = Net(s["network"].Text); if (n == null || !n.VideoReady) return;
            n.ShowVideo(done => { prepared = false; Count("reward", n.Name, 0); if (done) Link.Do("/claim/ad", won); });
        }
    }
}
