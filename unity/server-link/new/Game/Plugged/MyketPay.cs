// پرداخت مایکت با کتابخانه‌ی رسمی com.github.myketstore:myket-billing-unity (افزونه‌ی C# لازم نیست).
// فعال شدن: کتابخانه را به mainTemplate.gradle اضافه کن، NABARD_MYKET را به Scripting Define Symbols اندروید بده و myketKey را در services.json بنویس.
#if NABARD_MYKET
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nabard
{
    // نام شیء را خود کتابخانه تعیین کرده است: پیام‌هایش را به همین نام می‌فرستد
    public class MyketPay : MonoBehaviour
    {
        static readonly Dictionary<string, string> skuOf = new Dictionary<string, string>();
        AndroidJavaObject plugin; bool ready; Action<string, string> waiting;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Plug() => Ads.Ready += () =>
        {
            string key = Ads.Keys["myketKey"].Text; if (key == "" || Application.platform != RuntimePlatform.Android) return;
            var go = new GameObject("MyketPlugin.IABEventManager"); DontDestroyOnLoad(go); go.AddComponent<MyketPay>().Open(key);
        };
        void Open(string key)
        {
            try { using (var c = new AndroidJavaClass("ir.myket.billingclient.MyketIABPlugin")) plugin = c.CallStatic<AndroidJavaObject>("instance"); plugin.Call("init", key); }
            catch (Exception e) { Debug.LogWarning("myket " + e.Message); return; }
            Link.Pay = Buy; Link.Consume = token => { if (skuOf.TryGetValue(token, out var sku)) plugin.Call("consumeProduct", sku); };
        }
        void Buy(string sku, string player, Action<string, string> done)
        {
            if (!ready) { done(null, "مایکت پاسخ نداد. نصب و به‌روز بودنش را ببین"); return; }
            if (waiting != null) return; waiting = done; plugin.Call("purchaseProduct", sku, player);
        }
        void Answer(string token, string error) { var w = waiting; waiting = null; w?.Invoke(token, error); }
        static (string sku, string token) Read(Json p) { string sku = p["productId"].Text, token = p["purchaseToken"].Text; if (token == "") token = p["token"].Text; if (token != "") skuOf[token] = sku; return (sku, token); }

        // ---- این نام‌ها را کتابخانه صدا می‌زند
        void billingSupported(string _) { ready = true; plugin.Call("queryPurchases"); }
        void billingNotSupported(string why) { ready = false; Debug.LogWarning("myket " + why); }
        void queryPurchasesSucceeded(string json) { foreach (var p in Json.Read(json)) { var (sku, token) = Read(p); if (token != "") Link.AddReceipt(sku, token); } }
        void queryPurchasesFailed(string why) => Debug.LogWarning("myket " + why);
        void queryInventoryFailed(string why) => Debug.LogWarning("myket " + why);
        void purchaseSucceeded(string json) { var (_, token) = Read(Json.Read(json)); Answer(token == "" ? null : token, token == "" ? "رسید مایکت خوانده نشد؛ خودش پیگیری می‌شود" : null); }
        void purchaseFailed(string why) => Answer(null, why != null && why.IndexOf("cancel", StringComparison.OrdinalIgnoreCase) >= 0 ? "خرید لغو شد" : "خرید انجام نشد");
        void consumePurchaseSucceeded(string _) { }
        void consumePurchaseFailed(string why) => Debug.LogWarning("myket consume " + why);
    }
}
#endif
