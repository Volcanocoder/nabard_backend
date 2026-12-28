// ادیوری. فعال شدن: افزونه‌ی Adivery را وارد کن، NABARD_ADIVERY را به Scripting Define Symbols اندروید بده و adiveryApp را در services.json بنویس.
#if NABARD_ADIVERY
using System;
using AdiveryUnity;
using UnityEngine;

namespace Nabard
{
    public class AdiveryAds : IAdNetwork
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Plug() => Ads.Ready += () => { string app = Ads.Keys["adiveryApp"].Text; if (app != "") { Adivery.Configure(app); Ads.Networks.Add(new AdiveryAds()); } };

        public string Name => "adivery";
        BannerAd banner; string video; AdiveryListener listener; Action<bool> watched;

        public void ShowBanner(string unit, bool test, Action<bool> shown, Action clicked)
        {
            HideBanner(); var b = banner = new BannerAd(unit, BannerAd.TYPE_BANNER, BannerAd.POSITION_BOTTOM);
            b.OnAdLoaded += (_, e) => { if (banner == b) { b.Show(); shown(true); } }; b.OnError += (_, why) => { if (banner == b) shown(false); }; b.OnAdClicked += (_, e) => clicked(); b.LoadAd();
        }
        public void HideBanner() { banner?.Hide(); banner?.Destroy(); banner = null; }

        public void PrepareVideo(string unit, bool test)
        {
            if (listener == null)
            {
                listener = new AdiveryListener(); listener.OnRewardedAdClosed += (_, r) => { var w = watched; watched = null; w?.Invoke(r.IsRewarded); };
                Adivery.AddListener(listener);
            }
            video = unit; Adivery.PrepareRewardedAd(unit);
        }
        public bool VideoReady => video != null && Adivery.IsLoaded(video);
        public void ShowVideo(Action<bool> done) { watched = done; Adivery.Show(video); }
    }
}
#endif
