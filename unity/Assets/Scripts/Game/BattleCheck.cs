// آزمون یکسان بودن نبرد روی گوشی و سرور. فقط در برنامه‌ی جدای «Battle check» اجرا می‌شود، نه در بازی.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace Nabard
{
    public class BattleCheck : MonoBehaviour
    {
        [Serializable] public class Play { public int at, side, slot, idx; public float x, y; }
        [Serializable]
        public class Record
        {
            public string mode; public int seed, level0, level1, ticks, winner;
            public List<string> deck0, deck1, mate0, mate1, hashes; public List<Play> plays;
        }
        [Serializable] class File { public string core; public List<Record> battles; }
        [Serializable] class CardList { public List<CardDef> cards; }

        const int Step = 300;
        volatile int done, bad, total; volatile string first = "", state = "running";

        void Start()
        {
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            var file = JsonUtility.FromJson<File>(Resources.Load<TextAsset>("battle_check").text);
            var cards = JsonUtility.FromJson<CardList>("{\"cards\":" + Resources.Load<TextAsset>("Data/cards").text + "}").cards;
            total = file.battles.Count;
            Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < file.battles.Count; i++)
                    {
                        int at = Differs(file.battles[i], cards);
                        if (at >= 0) { if (first == "") first = "battle " + i + " (" + file.battles[i].mode + ") tick " + at; bad++; }
                        done++;
                    }
                    state = bad == 0 ? "OK" : "DIFFERENT";
                }
                catch (Exception e) { state = "ERROR " + e.Message; }
                Debug.Log("BATTLE_CHECK " + state + " same=" + (done - bad) + "/" + total + " " + first);
            });
        }

        /// <summary>First tick where this device got another result, or -1.</summary>
        public static int Differs(Record r, List<CardDef> cards)
        {
            bool two = r.mode != "pvp";
            var b = new Battle(cards, new BattleConfig
            {
                deck0 = new List<string>(r.deck0), deck1 = new List<string>(r.deck1), level0 = r.level0, level1 = r.level1, seed = r.seed, pvp = true,
                two = two, hmate0 = two, hmate1 = r.mode == "four", ai1 = r.mode == "coop",
                mate0 = two ? new List<string>(r.mate0) : null, mate1 = two ? new List<string>(r.mate1) : null
            });
            int next = 0, seen = 0, t = 0;
            for (; t < 12000 && !b.over; t++)
            {
                while (next < r.plays.Count && r.plays[next].at <= t) { var p = r.plays[next++]; b.PlayAs(p.side, p.slot, p.idx, p.x, p.y); }
                b.Tick(Battle.DT); b.fx.Clear();
                if (t % Step == 0 && (seen >= r.hashes.Count || Hash(b).ToString() != r.hashes[seen++])) return t;
            }
            return t == r.ticks && Hash(b).ToString() == r.hashes[r.hashes.Count - 1] ? -1 : t;
        }

        static long Hash(Battle b)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                foreach (var e in b.ents)
                {
                    h = (h ^ e.id) * 1099511628211L; h = (h ^ e.team) * 1099511628211L;
                    h = (h ^ BitConverter.SingleToInt32Bits(e.x)) * 1099511628211L; h = (h ^ BitConverter.SingleToInt32Bits(e.y)) * 1099511628211L;
                    h = (h ^ BitConverter.SingleToInt32Bits(e.hp)) * 1099511628211L; h = (h ^ (e.alive ? 1 : 0)) * 1099511628211L;
                }
                for (int t = 0; t < 2; t++) h = (h ^ BitConverter.SingleToInt32Bits(b.teams[t].farr)) * 1099511628211L;
                return h;
            }
        }

        void OnGUI()
        {
            var s = new GUIStyle(GUI.skin.label) { fontSize = Screen.width / 14, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            s.normal.textColor = state == "OK" ? Color.green : state == "running" ? Color.white : Color.red;
            GUI.Label(new Rect(0, 0, Screen.width, Screen.height), state + "\n" + (done - bad) + " / " + total + "\n" + first + "\n" + SystemInfo.deviceModel, s);
        }
    }
}
