// پرداخت کافه‌بازار با افزونه‌ی رسمی Poolakey. فعال شدن: افزونه را وارد کن، NABARD_BAZAAR را به Scripting Define Symbols اندروید بده و bazaarKey (کلید RSA پنل بازار) را در services.json بنویس.
#if NABARD_BAZAAR
using System;
using System.Threading.Tasks;
using Bazaar.Data;
using Bazaar.Poolakey;
using UnityEngine;

namespace Nabard
{
    public static class BazaarPay
    {
        static Payment payment; static bool connected;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Plug() => Ads.Ready += () =>
        {
            string key = Ads.Keys["bazaarKey"].Text; if (key == "") return;
            payment = new Payment(new PaymentConfiguration(SecurityCheck.Enable(key)));
            Link.Pay = (sku, player, done) => _ = Buy(sku, player, done);
            Link.Consume = token => _ = Consume(token);
            _ = Unfinished();
        };

        static async Task<bool> Connect()
        {
            if (connected) return true;
            var r = await payment.Connect(); return connected = r.status == Status.Success;
        }
        static async Task Buy(string sku, string player, Action<string, string> done)
        {
            try
            {
                if (!await Connect()) { done(null, "کافه‌بازار پاسخ نداد. نصب و به‌روز بودنش را ببین"); return; }
                var r = await payment.Purchase(sku, payload: player);
                if (r.status == Status.Success) done(r.data.purchaseToken, null);
                else done(null, r.status == Status.Canceled ? "خرید لغو شد" : r.status == Status.LoginBazaar ? "اول در کافه‌بازار وارد حسابت شو" : r.status == Status.UpdateBazaar ? "کافه‌بازار را به‌روز کن" : r.status == Status.InstallBazaar ? "کافه‌بازار نصب نیست" : "خرید انجام نشد");
                if (r.status == Status.Disconnected) connected = false;
            }
            catch (Exception e) { Debug.LogWarning("bazaar pay " + e.Message); connected = false; done(null, "خرید انجام نشد. اگر پول کم شده، خودش پیگیری می‌شود"); }
        }
        static async Task Consume(string token)
        {
            try { if (await Connect()) await payment.Consume(token); } catch (Exception e) { Debug.LogWarning("bazaar consume " + e.Message); }
        }
        // خریدی که پولش رفته ولی بازی پیش از رسیدن جایزه بسته شده است
        static async Task Unfinished()
        {
            try
            {
                if (!await Connect()) return;
                var r = await payment.GetPurchases(Bazaar.Poolakey.Data.SKUDetails.Type.inApp);
                if (r.status == Status.Success && r.data != null) foreach (var p in r.data) Link.AddReceipt(p.productId, p.purchaseToken);
            }
            catch (Exception e) { Debug.LogWarning("bazaar unfinished " + e.Message); }
        }
    }
}
#endif
