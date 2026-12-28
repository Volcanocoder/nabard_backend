// نبرد پهلوانان — هسته‌ی نبرد (پورت کامل engine.js نسخه‌ی وب)
// کد خالص #C است و به UnityEngine وابسته نیست تا بتوان آن را بیرون از Unity هم آزمود.
// مختصات: x از ۰ تا ۱۸ (چپ به راست)، y از ۰ تا ۳۲ (تیم ۰ = آبی پایین، تیم ۱ = سرخ بالا).
using System;
using System.Collections.Generic;
using System.Linq;

namespace Nabard
{
    [Serializable]
    public class CardDef
    {
        public string id, name, type, rarity, role, note, targets;
        public int cost, count, arena;
        public float hp, dmg, hit, speed, range;
        public bool fly;
        public bool IsSpell => type == "spell";
        public bool IsBuilding => type == "building";
        public bool IsTroop => type == "troop";
    }

    public enum TG { Ground, GroundAir, Building, Ally, All, None }

    public class Ent
    {
        public int id; public string kind, sub, cid, name, rarity;
        public int team, lane;
        public float x, y, hp, maxHp, dmg, hit, speed, range, radius, m = 1;
        public TG tg; public bool fly, jump, alive = true, active = true;
        public float invT, slowT, splash, atk = 0.4f, retarget, buffT, poisonT, deployT, life, timer, age, chargeDist, armorFlat, minRange, poisonD;
        public bool charged, firstDouble, hidden, revealed, fired, frozen; public float holdT; public int ttype;   // نیروی برج کناری: ۰ کمان‌دار، ۱ منجنیق‌انداز، ۲ تندتیر
        public int hits, lastTid = -1; public int tierArm, tierPw, lvl = 1; public int hitN;
        public Ent target; public int br = -1;
        // هوش حرکت: دور زدن مانع، رهایی از گیر، رقص رزمی و جاخالی
        public int obs = -1, obsSide = 1; public float lx, ly, stuckT, sideT, evadeCd, shield, burnT; public int sideDir = 1, skN; public bool reborn, landed;
        public Skill sk7, sk11; public float moved;   // جابه‌جایی همین تیک (نما برای پویانمایی قدم‌ها می‌خواند)
        public bool IsTower => kind == "tower";
        public bool IsTroop => kind == "troop";
    }

    public class TeamState
    {
        public List<string> hand, queue; public float farr = 5; public int level = 1;
        public Dictionary<string, int> lv, arm, pw;
        public bool[] pocket = new bool[2]; public float aiCd; public bool isAI; public HashSet<string> evo; // کارت‌های تکامل‌یافته: ۲۰٪ جان و ضربه بیشتر
        public int deployed; public HashSet<string> abUsed = new HashSet<string>();
    }

    public enum FxKind { Ring, Puff, Line, Log, Zone, Spawn, Evade, Skill }

    // قدرت‌های ویژه‌ی هر کاراکتر که با سطح باز می‌شوند (سطح ۷ و ۱۱)
    public class Skill { public string k, name, desc; public float a, b; public Skill(string k, float a, float b, string name, string desc) { this.k = k; this.a = a; this.b = b; this.name = name; this.desc = desc; } }
    public static class Skills
    {
        public const int L1 = 7, L2 = 11, L3 = 15;
        static Skill S(string k, float a, float b, string n, string d) => new Skill(k, a, b, n, d);
        public static readonly Dictionary<string, Skill[]> MAP = new Dictionary<string, Skill[]> {
            { "rostam", new[] { S("shock", 2.4f, 1.2f, "نعره‌ی رستم", "با فرودش زمین می‌لرزد و دشمنان نزدیک پس رانده می‌شوند"), S("reborn", .30f, 0, "زور تهمتن", "یک بار با ۳۰٪ جان از مرگ برمی‌خیزد") } },
            { "sohrab", new[] { S("knock", 3, 1.3f, "خشم جوان", "هر سومین ضربه دشمن را به عقب پرت می‌کند"), S("killheal", .22f, 0, "خون پهلوان", "با هر پیروزی ۲۲٪ جانش بازمی‌گردد") } },
            { "esfandiyar", new[] { S("reflect", .18f, 0, "بازتاب رویین", "۱۸٪ هر ضربه به مهاجم برمی‌گردد"), S("armor", 25, 0, "زره زرتشت", "از هر ضربه ۲۵ واحد دیگر هم کم می‌شود") } },
            { "siavash", new[] { S("burn", 3, 0, "دم آتش", "دشمنِ ضربه‌خورده ۳ ثانیه می‌سوزد"), S("shield", .20f, 0, "پاکی آتش", "با سپری از آتش به‌اندازه‌ی ۲۰٪ جان می‌آید") } },
            { "kaveh", new[] { S("nstun", 4, .7f, "پتک گران", "هر چهارمین ضربه ۰٫۷ ثانیه گیج می‌کند"), S("nsmash", 3, 2.0f, "سندان‌کوب", "هر سومین ضربه در شعاع ۲ خانه می‌کوبد") } },
            { "arash", new[] { S("double", 4, 0, "تیر جفت", "هر چهارمین بار دو تیر می‌اندازد"), S("exec", 1.5f, 0, "نشانه‌ی مرگ", "به دشمن زیر ۳۰٪ جان ۵۰٪ بیشتر آسیب می‌زند") } },
            { "zal", new[] { S("slow", 1.2f, 0, "اندرز پیر", "ضربه‌ی عصا دشمن را کند می‌کند"), S("aura", 26, 3, "پر سیمرغ", "هر ۱٫۵ ثانیه به یاران نزدیک جان می‌دهد") } },
            { "bijan", new[] { S("leech", .14f, 0, "تشنه‌ی نبرد", "۱۴٪ ضربه‌اش جان می‌شود"), S("evade", 5, 0, "چرخ و گریز", "هر ۵ ثانیه یک ضربه را جاخالی می‌دهد") } },
            { "giv", new[] { S("nstun", 4, .6f, "گیر نیزه", "هر چهارمین ضربه دشمن را میخکوب می‌کند"), S("chain", 3, .8f, "نیزه‌ی گذران", "هر سومین ضربه از دشمن می‌گذرد و به نفر پشتی می‌رسد") } },
            { "faramarz", new[] { S("slow", 1.0f, 0, "تیر سنگین", "تیرهایش دشمن را کند می‌کند"), S("double", 5, 0, "تیر جفت", "هر پنجمین بار دو تیر می‌اندازد") } },
            { "farhad", new[] { S("shield", .15f, 0, "پوست سنگ", "با سپر سنگی ۱۵٪ جان می‌آید"), S("nsmash", 3, 1.8f, "کوه‌شکاف", "هر سومین تیشه زمین را می‌شکافد") } },
            { "afrasiab", new[] { S("leech", .15f, 0, "جادوی تاریک", "۱۵٪ ضربه‌اش جان می‌شود"), S("death", 2.2f, 1.6f, "نفرین توران", "با مرگش موج تاریکی دشمنان را می‌زند") } },
            { "garsivaz", new[] { S("nstun", 3, .6f, "گرز کین", "هر سومین ضربه گیج می‌کند"), S("exec", 1.5f, 0, "بی‌رحم", "به دشمن زیر ۳۰٪ جان ۵۰٪ بیشتر آسیب می‌زند") } },
            { "kamus", new[] { S("nsmash", 3, 1.9f, "تبر دودم", "هر سومین ضربه در شعاع ۱٫۹ خانه می‌برد"), S("armor", 18, 0, "پوست کرگدن", "از هر ضربه ۱۸ واحد کم می‌شود") } },
            { "zahhak", new[] { S("leech", .16f, 0, "خوراک ماران", "مارها ۱۶٪ ضربه را به جان بدل می‌کنند"), S("death", 2.3f, 1.5f, "زهر واپسین", "با مرگش زهر به پیرامون می‌پاشد") } },
            { "gordafarid", new[] { S("evade", 4, 0, "سوار چابک", "هر ۴ ثانیه یک ضربه را جاخالی می‌دهد"), S("killhaste", 3, 0, "شور دژ سپید", "پس از هر پیروزی ۳ ثانیه تند می‌شود") } },
            { "tahmineh", new[] { S("evade", 4.5f, 0, "رقص شمشیر", "هر ۴٫۵ ثانیه یک ضربه را جاخالی می‌دهد"), S("double", 4, 0, "دو ضرب", "هر چهارمین بار دو ضربه‌ی پیاپی می‌زند") } },
            { "manijeh", new[] { S("shield", .25f, 0, "چادر افسون", "با سپر ۲۵٪ جان می‌آید"), S("reborn", .4f, 0, "مهر بیژن", "یک بار با ۴۰٪ جان برمی‌خیزد") } },
            { "separdar", new[] { S("shield", .22f, 0, "سپر دوم", "با سپری به‌اندازه‌ی ۲۲٪ جان می‌آید"), S("reflect", .15f, 0, "سپر خاردار", "۱۵٪ ضربه به مهاجم برمی‌گردد") } },
            { "piyadegan", new[] { S("armor", 8, 0, "زره زنجیر", "از هر ضربه ۸ واحد کم می‌شود"), S("exec", 1.4f, 0, "هم‌ضربه", "به دشمن کم‌جان ۴۰٪ بیشتر آسیب می‌زنند") } },
            { "nizedar", new[] { S("double", 5, 0, "دو نیزه", "هر پنجمین بار دو نیزه می‌اندازند"), S("slow", .8f, 0, "نیزه‌ی پاگیر", "نیزه‌ها دشمن را کند می‌کنند") } },
            { "tirandaz", new[] { S("burn", 2, 0, "تیر آتشین", "دشمن ۲ ثانیه می‌سوزد"), S("double", 4, 0, "رگبار", "هر چهارمین بار دو تیر می‌اندازند") } },
            { "karkas", new[] { S("leech", .3f, 0, "لاشخور", "۳۰٪ ضربه‌شان جان می‌شود"), S("killhaste", 3, 0, "بوی خون", "پس از هر شکار ۳ ثانیه تند می‌شوند") } },
            { "divsepid", new[] { S("shock", 2.4f, .5f, "فرود دیو", "با فرودش دشمنان نزدیک پس رانده می‌شوند"), S("reflect", .12f, 0, "پوست دیو", "۱۲٪ ضربه به مهاجم برمی‌گردد") } },
            { "akvan", new[] { S("nstun", 3, .8f, "سنگ گیج‌کننده", "هر سومین سنگ ۰٫۸ ثانیه گیج می‌کند"), S("shield", .2f, 0, "پوست باد", "با سپر ۲۰٪ جان می‌آید") } },
            { "atashpare", new[] { S("burn", 3, 0, "خاکستر داغ", "بازمانده‌ها ۳ ثانیه می‌سوزند"), S("death", 1.5f, .6f, "شعله‌ی دوم", "اگر پیش از رسیدن بیفتد هم منفجر می‌شود") } },
            { "gorgan", new[] { S("leech", .2f, 0, "دندان خونین", "۲۰٪ ضربه‌شان جان می‌شود"), S("exec", 1.5f, 0, "شکار زخمی", "به دشمن کم‌جان ۵۰٪ بیشتر آسیب می‌زنند") } },
            { "ezhdeha", new[] { S("burn", 3, 0, "آتش پایدار", "دشمن ۳ ثانیه می‌سوزد"), S("shield", .2f, 0, "پولک آهنین", "با سپر ۲۰٪ جان می‌آید") } },
            { "rakhsh", new[] { S("knock", 2, 1.2f, "لگد رخش", "هر دومین ضربه دشمن را پرت می‌کند"), S("evade", 3, 0, "چابک‌پا", "هر ۳ ثانیه یک ضربه را جاخالی می‌دهد") } },
            { "simorgh", new[] { S("slow", 1.2f, 0, "باد بال", "ضربه‌اش دشمن را کند می‌کند"), S("reborn", .35f, 0, "نوزایی", "یک بار با ۳۵٪ جان از خاکستر برمی‌خیزد") } },
            { "kavus", new[] { S("shield", .18f, 0, "تخت زرین", "با سپر ۱۸٪ جان می‌آید"), S("nstun", 2, .6f, "سایه‌ی تخت", "هر دومین ضربه ساختمان را ۰٫۶ ثانیه از کار می‌اندازد") } },
            { "kamankhaneh", new[] { S("burn", 2, 0, "تیر آتشین", "دشمن ۲ ثانیه می‌سوزد"), S("double", 4, 0, "رگبار", "هر چهارمین بار دو تیر می‌اندازد") } },
            { "manjaniq", new[] { S("burn", 3, 0, "گلوله‌ی آتش", "دشمن ۳ ثانیه می‌سوزد"), S("nstun", 2, .8f, "سنگ گران", "هر دومین سنگ گیج می‌کند") } },
            { "badgir", new[] { S("slow", 1, 0, "باد سرد", "دشمن کند می‌شود"), S("nstun", 4, .7f, "گرد و خاک", "هر چهارمین ضربه گیج می‌کند") } },
        };
        public static Skill Get(string id, int i) => id != null && MAP.TryGetValue(id, out var a) && i < a.Length ? a[i] : null;
    }
    public class FxEv
    {
        public FxKind k; public float x, y, r, t, x2, y2, w = 1; public string color, cid; public bool tower; public int team;
    }

    [Serializable] public class RPlay { public int k, t, i; public float x, y; }   // یک حرکت بازیکن: شماره‌ی تیک، تیم، شماره‌ی کارت در دست، جا
    public class BattleConfig
    {
        public List<string> deck0, deck1; public int level0 = 1, level1 = 1;
        public Dictionary<string, int> lv0, arm0, pw0; public bool bothAI; public int seed = -1; public bool pvp; public float elixirMul = 1, startElixir = 5; public HashSet<string> evo0; public int tower0, tower1; public bool ai1, hmate0, hmate1; public bool sudden, rage; /* مرگ ناگهانی: اولین برج = برد | خشم: نیروها همیشه تند و تیزند */ public bool two; public List<string> mate0, mate1;   // نبرد ۲به۲: هر طرف یک یار هوش مصنوعی با دسته‌ی خودش // چالش‌ها و تکامل // pvp: هر دو تیم انسانی‌اند (سرور آنلاین)
    }

    public class Battle
    {
        // برج‌ها (سطح ۱). TW_HP و TW_DMG ضریب سختی برج‌اند: از ۱.۶.۱ چهل درصد محکم‌تر و پرزورتر، تا هیچ کارت ۴ فری تنهایی برج نیندازد
        public const float KING_HP = 2400, SIDE_HP = 1400, KING_DMG = 70, SIDE_DMG = 50; public static float TW_HP = 1.4f, TW_DMG = 1.4f;
        public const float W = 18, H = 32, R0 = 14, R1 = 18, DT = 1f / 30f;
        public static readonly float[] BR = { 4, 14 };
        static readonly Dictionary<string, TG> TGMAP = new Dictionary<string, TG> {
            { "زمین", TG.Ground }, { "زمین و هوا", TG.GroundAir }, { "ساختمان", TG.Building }, { "متحدان", TG.Ally }, { "همه", TG.All }, { "—", TG.None } };
        static readonly Dictionary<string, float> LIFE = new Dictionary<string, float> { { "kamankhaneh", 30 }, { "manjaniq", 30 }, { "atashkadeh", 70 }, { "karvansara", 40 }, { "badgir", 30 } };
        static readonly Dictionary<string, float> SPLASH = new Dictionary<string, float> { { "kaveh", 1.3f }, { "ezhdeha", 1.2f }, { "akvan", 1.5f }, { "manjaniq", 1.5f }, { "atashpare", 1.3f }, { "kavus", 1.5f }, { "bijan", 1.25f } };

        public readonly Dictionary<string, CardDef> cards = new Dictionary<string, CardDef>();
        public List<Ent> ents = new List<Ent>();
        public readonly List<FxEv> fx = new List<FxEv>();        // رویدادهای نمایشی این فریم (نما آن‌ها را برمی‌دارد)
        public readonly TeamState[] teams = new TeamState[2];
        public readonly TeamState[] mates = new TeamState[2]; TeamState actor; public bool two;
        public float elixirMul = 1;
        // بازپخش: منطق نبرد قطعی است؛ با همان تنظیمات و حرکت‌های بازیکن، نبرد دقیقاً تکرار می‌شود
        public int spells0; public Dictionary<string, int> plays0 = new Dictionary<string, int>(); public int seedUsed, ticks; public BattleConfig cfg; public List<RPlay> log = new List<RPlay>(); public List<RPlay> replay; int replayIdx; public float replayEnd = -1; public int replayWinner = -1;
        public float time; public bool over; public int winner = -2; public int[] crowns = new int[2];
        readonly Random rng;
        int nid = 1;

        class Pending { public float t; public Action fn; public bool done; }
        public class Zone { public int team; public float x, y, r, t; }
        public class Log { public int team; public float x, y, dir, d, dmg; public HashSet<int> hit = new HashSet<int>(); }
        readonly List<Pending> pending = new List<Pending>();
        public readonly List<Zone> zones = new List<Zone>();
        public readonly List<Log> logs = new List<Log>();

        public Battle(IEnumerable<CardDef> all, BattleConfig cfg)
        {
            seedUsed = cfg.seed >= 0 ? cfg.seed : Environment.TickCount & 0x7fffffff; this.cfg = cfg;
            rng = new Random(seedUsed);
            foreach (var c in all) cards[c.id] = c;
            for (int t = 0; t < 2; t++)
            {
                var deck = new List<string>(t == 0 ? cfg.deck0 : cfg.deck1);
                for (int i = deck.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); var tmp = deck[i]; deck[i] = deck[j]; deck[j] = tmp; }
                teams[t] = new TeamState
                {
                    hand = deck.Take(4).ToList(), queue = deck.Skip(4).ToList(), level = Math.Max(1, t == 0 ? cfg.level0 : cfg.level1),
                    lv = t == 0 ? cfg.lv0 : null, arm = t == 0 ? cfg.arm0 : null, pw = t == 0 ? cfg.pw0 : null,
                    aiCd = 2 + (float)rng.NextDouble() * 2, isAI = (!cfg.pvp && (t == 1 || cfg.bothAI)) || (cfg.ai1 && t == 1), farr = cfg.startElixir, evo = t == 0 ? cfg.evo0 : null
                };
            }
            if (cfg.two && cfg.mate0 != null && cfg.mate1 != null)
            {
                two = true;
                for (int t = 0; t < 2; t++)
                {
                    var deck = new List<string>(t == 0 ? cfg.mate0 : cfg.mate1);
                    for (int i = deck.Count - 1; i > 0; i--) { int j = rng.Next(i + 1); var tmp = deck[i]; deck[i] = deck[j]; deck[j] = tmp; }
                    mates[t] = new TeamState { hand = deck.Take(4).ToList(), queue = deck.Skip(4).ToList(), level = teams[t].level, aiCd = 3 + (float)rng.NextDouble() * 2, isAI = !((t == 0 && cfg.hmate0) || (t == 1 && cfg.hmate1)), farr = cfg.startElixir };
                }
            }
            elixirMul = cfg.elixirMul > 0 ? cfg.elixirMul : 1;
            InitTowers(cfg);
        }

        public float Rand() => (float)rng.NextDouble();
        public static bool AIv1, AIv1Team1; public static float AIspell = 2f, AIgo = 8.5f, AIsmall = 450f, AIsupport = 0.75f, AIdefMin = 0f, AImargin = 1.5f;   // آزمون: ربات قدیمی (برای مقایسه در شبیه‌ساز)
        // جرم برای هل‌دادن: نیروی سنگین (جان زیاد) و برج‌کوب از میان نیروهای سبک رد می‌شود، مثل غول در کلش
        static float Mass(Ent e) { float m = Math.Max(60f, e.maxHp); if (e.tg == TG.Building) m *= 3f; if (e.deployT > 0) m *= 0.5f; return m; }
        static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v;
        static float Dist(Ent a, Ent b) => (float)Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
        static float Hyp(float dx, float dy) => (float)Math.Sqrt(dx * dx + dy * dy);
        public static bool OnBridge(float x) => Math.Abs(x - BR[0]) <= 1.2f || Math.Abs(x - BR[1]) <= 1.2f;

        public float Mul(int t, string cid = null)
        {
            var T = teams[t]; int L = T.level;
            if (T.lv != null && cid != null && T.lv.TryGetValue(cid, out var l)) L = l;
            int p = 0; if (T.pw != null && cid != null) T.pw.TryGetValue(cid, out p);
            float ev = T.evo != null && cid != null && T.evo.Contains(cid) ? 1.2f : 1f;
            return (float)Math.Pow(1.1, L - 1) * (1 + 0.06f * p) * ev;
        }
        int PwOf(int t, string cid) { var T = teams[t]; int p = 0; if (T.pw != null && cid != null) T.pw.TryGetValue(cid, out p); return p; }
        int LvOf(int t, string cid) { var T = teams[t]; int L = T.level; if (T.lv != null && cid != null && T.lv.TryGetValue(cid, out var l)) L = l; return L; }
        int ArmOf(int t, string cid) { var T = teams[t]; return T.arm != null && cid != null && T.arm.TryGetValue(cid, out var a) ? a : 0; }

        Ent Mk(Ent o) { o.id = nid++; o.alive = true; o.atk = 0.4f; o.retarget = 0; o.target = null; ents.Add(o); return o; }
        void Fx(FxEv e) => fx.Add(e);

        void InitTowers(BattleConfig cfg)
        {
            for (int t = 0; t < 2; t++)
            {
                float m = Mul(t);
                Func<float, float> my = y => t == 0 ? y : H - y;
                void mkT(string sub, float x, float y, int lane)
                {
                    bool k = sub == "king";
                    Mk(new Ent
                    {
                        kind = "tower", sub = sub, team = t, lane = lane, x = x, y = my(y), hp = (k ? KING_HP : SIDE_HP) * m * TW_HP, maxHp = (k ? KING_HP : SIDE_HP) * m * TW_HP,
                        dmg = (k ? KING_DMG : SIDE_DMG) * m * TW_DMG, hit = k ? 1.0f : 0.8f, range = k ? 7 : 7.5f, tg = TG.GroundAir, radius = k ? 1.9f : 1.5f,
                        active = !k, name = k ? "ارگ" : "کمان‌برج", m = m
                    });
                }
                mkT("king", 9, 29.2f, -1); mkT("princess", 3.5f, 24.5f, 0); mkT("princess", 14.5f, 24.5f, 1);
                if (cfg.two) foreach (var e in ents) if (e.team == t && e.IsTower) { e.maxHp *= 1.5f; e.hp = e.maxHp; }   // در ۲به۲ برج‌ها محکم‌ترند
                // نیروی برج کناری بر پایه‌ی انتخاب بازیکن
                int tt = t == 0 ? cfg.tower0 : cfg.tower1;
                foreach (var e in ents) if (e.team == t && e.sub == "princess")
                {
                    e.ttype = tt;
                    if (tt == 1) { e.dmg *= 1.9f; e.hit = 1.7f; e.range = 6.5f; e.splash = 1.3f; e.tg = TG.Ground; e.name = "منجنیق‌برج"; }
                    else if (tt == 2) { e.dmg *= .5f; e.hit = .42f; e.range = 7f; e.name = "تندتیر"; }
                }
            }
        }

        // آیا تیم t می‌تواند این کارت را در (x,y) بگذارد؟ (با «جیب» پس از شکستن کمان‌برج حریف)
        public bool CanDeploy(int t, float x, float y, CardDef c)
        {
            if (c.IsSpell) return x >= 0 && x <= W && y >= 0 && y <= H;
            if (x < 0.5f || x > W - 0.5f) return false;
            bool mine = t == 0 ? y >= R1 + 0.3f && y <= H - 0.5f : y <= R0 - 0.3f && y >= 0.5f;
            if (mine) return true;
            int lane = x < 9 ? 0 : 1;
            if (!teams[t].pocket[lane]) return false;
            return t == 0 ? y >= 8 && y < R0 + 0.5f : y <= 24 && y > R1 - 0.5f;
        }

        // فقط برای آزمایش خودکار (بدون هزینه و بدون محدودیت محدوده)
        public void SpawnForTest(int t, string id, float x, float y) { if (cards.TryGetValue(id, out var c) && !c.IsSpell) { if (c.IsBuilding) SpawnBuilding(t, c, x, y); else SpawnTroops(t, c, x, y); } }

        // قهرمان‌ها: قدرت فعال، یک بار در هر نبرد، ۴ فر؛ ورودی با idx برابر ۱۰ تا ۱۲ می‌آید
        public static readonly string[] HEROES = { "rostam", "esfandiyar", "simorgh" };
        public const float HERO_COST = 4;
        public bool CanAbility(int t, string cid)
        {
            var T = actor ?? teams[t];
            return !over && T.farr >= HERO_COST && !T.abUsed.Contains(cid) && ents.Any(e => e.alive && e.team == t && e.cid == cid && e.deployT <= 0);
        }
        public bool Ability(int t, string cid)
        {
            if (!CanAbility(t, cid)) return false;
            var T = actor ?? teams[t]; var h = ents.First(e => e.alive && e.team == t && e.cid == cid && e.deployT <= 0);
            T.farr -= HERO_COST; T.abUsed.Add(cid);
            switch (cid)
            {
                case "rostam":      // یورش رخش: ۶ ثانیه تند و تیز و کوبش ناحیه‌ای
                    h.buffT = 6; Fx(new FxEv { k = FxKind.Ring, x = h.x, y = h.y, r = 3, t = 0.5f, color = "#b3262e", cid = "rostam" }); Area(t, h.x, h.y, 3, h.dmg * 2, 0.3f, true); break;
                case "esfandiyar":  // روئین‌تنی: ۴ ثانیه آسیب نمی‌بیند
                    h.invT = 4; Fx(new FxEv { k = FxKind.Ring, x = h.x, y = h.y, r = 1.8f, t = 0.6f, color = "#ffe08a", cid = "esfandiyar" }); break;
                case "simorgh":     // بال‌گشایی: ۳۰٪ جان همه‌ی نیروهای خودی برمی‌گردد
                    foreach (var o in ents) if (o.alive && o.team == t && o.IsTroop) { o.hp = Math.Min(o.maxHp, o.hp + o.maxHp * 0.3f); Fx(new FxEv { k = FxKind.Ring, x = o.x, y = o.y, r = 1.2f, t = 0.4f, color = "#3fe0a0", cid = "heal" }); }
                    break;
            }
            return true;
        }

        // ۲به۲ آنلاین: slot ۰ = بازیکن اصلی تیم، slot ۱ = یار انسانی همان تیم (دست و فر جدا)
        public bool PlayAs(int t, int slot, int idx, float x, float y)
        {
            if (slot != 1 || !two || mates[t] == null) return Play(t, idx, x, y);
            if (idx < 0 || (idx > 3 && idx < 10)) return false;
            actor = mates[t]; try { return PlayInner(t, idx, x, y); } finally { actor = null; }
        }
        public bool Play(int t, int idx, float x, float y)
        {
            bool ok = PlayInner(t, idx, x, y);
            if (ok && replay == null && actor == null && !teams[t].isAI) log.Add(new RPlay { k = ticks, t = t, i = idx, x = x, y = y });
            return ok;
        }
        bool PlayInner(int t, int idx, float x, float y)
        {
            if (over) return false;
            if (idx >= 10) return idx - 10 < HEROES.Length && Ability(t, HEROES[idx - 10]);
            var T = actor ?? teams[t]; var id = T.hand[idx];
            if (!cards.TryGetValue(id, out var c) || T.farr < c.cost || !CanDeploy(t, x, y, c)) return false;
            T.farr -= c.cost; T.deployed++;
            var next = T.queue[0]; T.queue.RemoveAt(0); T.queue.Add(id); T.hand[idx] = next;
            if (c.IsSpell && t == 0) spells0++;
            if (t == 0 && actor == null) { plays0.TryGetValue(id, out var pn); plays0[id] = pn + 1; }
            if (c.IsSpell) Cast(t, c, x, y); else if (c.IsBuilding) SpawnBuilding(t, c, x, y); else SpawnTroops(t, c, x, y);
            Fx(new FxEv { k = FxKind.Spawn, x = x, y = y, r = 1, t = 0.5f, cid = c.id, team = t });
            return true;
        }


        // میدان آزمون: همه‌ی نیروها و ساختمان‌ها هم‌زمان در نیمه‌ی خودی چیده می‌شوند تا مدل، انیمیشن و تجهیزات همه یک‌جا دیده شود.
        // برج‌ها خیلی پرجان می‌شوند و حریف کارتی نمی‌گذارد تا نبرد زود تمام نشود.
        public bool testAll;
        public void SpawnAllTest()
        {
            testAll = true; teams[1].isAI = false;
            foreach (var e in ents) if (e.IsTower) { e.maxHp *= 40; e.hp = e.maxHp; }
            var troops = cards.Values.Where(c => c.IsTroop).OrderBy(c => c.cost).ThenBy(c => c.id).ToList();
            // موج‌های ۶تایی هر ۱۴ ثانیه، در یک ردیف باز جلوی برج‌ها؛ هر موج ۸ ثانیه می‌ایستد و بعد حمله می‌کند
            int per = 6;
            for (int w = 0; w * per < troops.Count; w++)
            {
                var wave = troops.Skip(w * per).Take(per).ToList();
                Action go = () =>
                {
                    for (int i = 0; i < wave.Count; i++)
                    {
                        int before = ents.Count; SpawnTroops(0, wave[i], 1.8f + i * 2.9f, H - 11.3f);
                        for (int k = before; k < ents.Count; k++) ents[k].holdT = 8f;
                    }
                };
                if (w == 0) go(); else pending.Add(new Pending { t = w * 14f, fn = go });
            }
            var bl = cards.Values.Where(c => c.IsBuilding).OrderBy(c => c.id).ToList();
            for (int i = 0; i < bl.Count; i++) SpawnBuilding(0, bl[i], 2f + i * 3.5f, H - 5.2f);
        }

        Ent Proto(int t, CardDef c)
        {
            float m = Mul(t, c.id), ar = 1 + 0.08f * ArmOf(t, c.id);
            bool fly = c.id == "karkas" || c.id == "ezhdeha" || c.id == "simorgh" || c.id == "kavus";
            float hp = c.hp * m * ar;
            var ne = new Ent
            {
                kind = c.IsBuilding ? "building" : "troop", cid = c.id, name = c.name, team = t, hp = hp, maxHp = hp, dmg = c.dmg * m, hit = c.hit > 0 ? c.hit : 1,
                speed = c.speed, range = c.range, tg = TGMAP.TryGetValue(c.targets ?? "", out var tg) ? tg : TG.Ground, fly = fly, jump = c.id == "rakhsh",
                splash = SPLASH.TryGetValue(c.id, out var sp) ? sp : 0, rarity = c.rarity,
                radius = c.IsBuilding ? 1.4f : (c.hp >= 1500 ? 0.8f : c.hp < 150 ? 0.35f : 0.5f), deployT = 1.0f, m = m,
                armorFlat = c.id == "esfandiyar" ? 25 : 0, firstDouble = c.id == "gordafarid",
                tierArm = ArmOf(t, c.id), tierPw = PwOf(t, c.id), lvl = LvOf(t, c.id)
            };
            if (ne.lvl >= Skills.L1) ne.sk7 = Skills.Get(c.id, 0);
            if (ne.lvl >= Skills.L2) ne.sk11 = Skills.Get(c.id, 1);
            foreach (var s in new[] { ne.sk7, ne.sk11 }) if (s != null) { if (s.k == "shield") ne.shield += hp * s.a; else if (s.k == "armor") ne.armorFlat += s.a; }
            if (ne.lvl >= Skills.L3 && !c.IsBuilding) ne.shield += hp * .12f;   // سطح ۱۵ «فره ایزدی»
            return ne;
        }

        void SpawnTroops(int t, CardDef c, float x, float y)
        {
            int n = Math.Max(1, c.count);
            for (int i = 0; i < n; i++)
            {
                double a = (double)i / n * Math.PI * 2; float r = n == 1 ? 0 : 0.45f + 0.08f * n;
                var p = Proto(t, c); p.x = Clamp(x + (float)Math.Cos(a) * r, 0.4f, W - 0.4f); p.y = Clamp(y + (float)Math.Sin(a) * r, 0.4f, H - 0.4f);
                Mk(p);
            }
        }

        void SpawnBuilding(int t, CardDef c, float x, float y)
        {
            var p = Proto(t, c); p.x = x; p.y = y; p.life = LIFE.TryGetValue(c.id, out var l) ? l : 30; p.speed = 0;
            if (c.id == "badgir") { p.hidden = true; p.revealed = false; }
            if (c.id == "manjaniq") p.minRange = 3.5f;
            if (c.id == "atashkadeh" || c.id == "karvansara") { p.tg = TG.None; p.dmg = 0; }
            Mk(p);
        }

        void Extra(int t, string kind, float x, float y, float hp, float dmg, float hit, float speed, float range, TG tg, float radius)
        {
            float m = Mul(t);
            Mk(new Ent
            {
                kind = "troop", cid = kind, name = kind == "turani" ? "تورانی" : kind == "divcheh" ? "دیوبچه" : "نیزه‌دار", team = t, x = Clamp(x, 0.4f, W - 0.4f), y = Clamp(y, 0.4f, H - 0.4f),
                hp = hp * m, maxHp = hp * m, dmg = dmg * m, hit = hit, speed = speed, range = range, tg = tg, radius = radius, deployT = 0.6f, m = m, rarity = "عادی"
            });
        }

        void Cast(int t, CardDef c, float x, float y)
        {
            float m = Mul(t, c.id);
            switch (c.id)
            {
                case "tirbaran":
                    pending.Add(new Pending { t = 0.5f, fn = () => { Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 4, t = 0.4f, color = "#e8a317", cid = "tirbaran" }); Area(t, x, y, 4, c.dmg * m, 0.3f, false); } });
                    Fx(new FxEv { k = FxKind.Line, x = x, y = y + (t == 0 ? 14 : -14), x2 = x, y2 = y, t = 0.5f, cid = "tirbaran", team = t });
                    break;
                case "azargoshasp":
                    pending.Add(new Pending { t = 0.6f, fn = () => { Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 2.5f, t = 0.5f, color = "#ff6a1a", cid = "azargoshasp" }); Area(t, x, y, 2.5f, c.dmg * m, 0.3f, true); } });
                    Fx(new FxEv { k = FxKind.Line, x = 9, y = t == 0 ? 31 : 1, x2 = x, y2 = y, t = 0.6f, cid = "azargoshasp", team = t });
                    break;
                case "damavand":   // یخ‌بندان: دشمنان (نیرو، ساختمان، برج) درون شعاع ۴ ثانیه از کار می‌افتند
                    pending.Add(new Pending { t = 0.35f, fn = () =>
                    {
                        Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 3, t = 0.6f, color = "#9fe4ff", cid = "damavand" });
                        foreach (var o in ents) if (o.alive && o.team != t && Math.Sqrt((o.x - x) * (o.x - x) + (o.y - y) * (o.y - y)) <= 3 + 0.4f) { o.holdT = Math.Max(o.holdT, 4f); o.frozen = true; }
                        Area(t, x, y, 3, c.dmg * m, 0.3f, false);
                    } });
                    break;
                case "nushdaru":   // نوشدارو: در ۲ ثانیه جانِ نیروهای خودی درون شعاع ۳ را برمی‌گرداند
                    for (int k = 0; k < 4; k++)
                    {
                        pending.Add(new Pending { t = 0.2f + k * 0.5f, fn = () =>
                        {
                            Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 3f, t = 0.8f, color = "#7CFFB2", cid = "nushdaru" });
                            foreach (var o in ents) if (o.alive && o.team == t && o.IsTroop && Hyp(o.x - x, o.y - y) <= 3.3f) o.hp = Math.Min(o.maxHp, o.hp + c.dmg * m / 4f);
                        } });
                    }
                    break;
                case "zahr":   // جام زهر: ۸ ثانیه آسیب پیوسته و کندی در شعاع ۳٫۵
                    for (int k = 0; k < 8; k++)
                    {
                        float at = 0.3f + k;
                        pending.Add(new Pending { t = at, fn = () =>
                        {
                            Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 3.5f, t = 0.9f, color = "#5fd34a", cid = "zahr" });
                            foreach (var o in ents) if (o.alive && o.team != t && Math.Sqrt((o.x - x) * (o.x - x) + (o.y - y) * (o.y - y)) <= 3.9f) { Poison(o, 1.2f, POISON_DPS * m * (o.IsTower ? .3f : 1f)); if (!o.IsTower) o.slowT = Math.Max(o.slowT, 1.2f); }
                            Area(t, x, y, 3.5f, c.dmg * m / 8f, 0.3f, false);
                        } });
                    }
                    break;
                case "tondar":   // تندر: سه دشمنِ پرجان درون شعاع ۳٫۵ را آذرخش می‌زند و حمله‌شان را از نو شروع می‌کند (برج ۳۰٪)
                    pending.Add(new Pending { t = 0.3f, fn = () =>
                    {
                        var hits = ents.Where(o => o.alive && o.team != t && Math.Sqrt((o.x - x) * (o.x - x) + (o.y - y) * (o.y - y)) <= 3.5f + o.radius * .5f).OrderByDescending(o => o.hp).ThenBy(o => o.id).Take(3).ToList();
                        Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 3.5f, t = 0.5f, color = "#fff3a0", cid = "tondar" });
                        foreach (var o in hits)
                        {
                            Fx(new FxEv { k = FxKind.Line, x = o.x, y = o.y, x2 = o.x, y2 = o.y, t = 0.15f, cid = "tondar", tower = true, team = t });
                            Hurt(o, c.dmg * m * (o.IsTower ? 0.3f : 1f), false);
                            if (o.alive && !o.IsTower) o.atk = Math.Max(o.atk, o.hit);
                        }
                    } });
                    break;
                case "gerdbad":   // گردباد: ۱٫۲ ثانیه نیروهای دشمن را به مرکز می‌کشد و کمی آسیب می‌زند
                    for (int k = 0; k < 6; k++)
                    {
                        float at = 0.2f + k * 0.2f;
                        pending.Add(new Pending { t = at, fn = () =>
                        {
                            Fx(new FxEv { k = FxKind.Ring, x = x, y = y, r = 5.5f, t = 0.3f, color = "#cfd8e6", cid = "gerdbad" });
                            foreach (var o in ents.ToArray())
                            {
                                if (!o.alive || o.team == t || !o.IsTroop) continue;
                                float dx = x - o.x, dy = y - o.y, d = (float)Math.Sqrt(dx * dx + dy * dy); if (d > 5.5f) continue;
                                float st = Math.Min(d, 0.55f); if (d > 1e-3f) { o.x = Clamp(o.x + dx / d * st, 0.3f, W - 0.3f); o.y = Clamp(o.y + dy / d * st, 0.3f, H - 0.3f); }
                                Hurt(o, c.dmg * m / 6f, false);
                            }
                        } });
                    }
                    break;
                case "derafsh": zones.Add(new Zone { team = t, x = x, y = y, r = 5, t = 6 }); Fx(new FxEv { k = FxKind.Zone, x = x, y = y, r = 5, t = 6, cid = "derafsh", team = t }); break;
                case "gurzgavsar": logs.Add(new Log { team = t, x = x, y = y, dir = t == 0 ? -1 : 1, dmg = c.dmg * m }); Fx(new FxEv { k = FxKind.Log, x = x, y = y, t = 11f / 6f, team = t, cid = "gurzgavsar" }); break;
                default: pending.Add(new Pending { t = 0.4f, fn = () => Area(t, x, y, Math.Max(2, c.range), Math.Max(c.dmg, 100) * m, 0.3f, false) }); break;
            }
        }

        public bool Valid(Ent a, Ent e)
        {
            if (!e.alive || e.team == a.team || (e.deployT > 0 && !e.IsTower)) return false;
            if (e.hidden && !e.revealed) return false;
            switch (a.tg)
            {
                case TG.Building: return !e.IsTroop;
                case TG.Ground: return !e.IsTroop || !e.fly;
                case TG.GroundAir: case TG.All: return true;
                default: return false;
            }
        }

        void Area(int t, float x, float y, float r, float dmg, float towerF, bool knock)
        {
            foreach (var e in ents.ToArray())
            {
                if (!e.alive || e.team == t || (e.hidden && !e.revealed)) continue;
                if (Hyp(e.x - x, e.y - y) - e.radius > r) continue;
                Hurt(e, e.IsTower ? dmg * towerF : dmg, false);
                if (knock && e.IsTroop && !e.fly && e.alive)
                {
                    float d = Hyp(e.x - x, e.y - y); if (d < 1e-4f) d = 1;
                    Push(e, (e.x - x) / d * 1.5f, (e.y - y) / d * 1.5f);
                }
            }
        }

        const float POISON_DPS = 12;   // آسیب زهر در ثانیه (سطح ۱)
        static void Poison(Ent o, float t, float dps) { o.poisonT = Math.Max(o.poisonT, t); o.poisonD = Math.Max(o.poisonD, dps); }
        public void Hurt(Ent e, float dmg, bool raw)
        {
            if (!e.alive || e.invT > 0) return;
            if (!raw && e.armorFlat > 0) dmg = Math.Max(dmg - e.armorFlat, dmg * 0.2f);
            if (e.shield > 0 && !raw) { float ab = Math.Min(e.shield, dmg); e.shield -= ab; dmg -= ab; if (e.shield <= 0) Fx(new FxEv { k = FxKind.Skill, x = e.x, y = e.y, r = 1, t = .4f, cid = "shieldbreak", team = e.team }); }
            e.hp -= dmg;
            if (e.sub == "king") e.active = true;
            if (e.hp <= 0)
            {
                var rb = Sk(e, "reborn");
                if (rb != null && !e.reborn) { e.reborn = true; e.hp = e.maxHp * rb.a; e.invT = .8f; e.holdT = Math.Max(e.holdT, .6f); Fx(new FxEv { k = FxKind.Skill, x = e.x, y = e.y, r = 1.6f, t = .8f, cid = "reborn", team = e.team }); return; }
                Kill(e);
            }
        }

        static Skill Sk(Ent e, string k) => e.sk7 != null && e.sk7.k == k ? e.sk7 : e.sk11 != null && e.sk11.k == k ? e.sk11 : null;
        // ضربه‌ی مستقیم: جاخالی و بازتاب این‌جا حساب می‌شود (طلسم و ضربه‌ی ناحیه‌ای جاخالی ندارد)
        void Strike(Ent e, Ent tg, float dmg)
        {
            var ev = Sk(tg, "evade");
            if (ev != null && tg.evadeCd <= 0 && tg.IsTroop && tg.holdT <= 0) { tg.evadeCd = ev.a; Fx(new FxEv { k = FxKind.Evade, x = tg.x, y = tg.y, x2 = e.x, y2 = e.y, r = tg.id, t = .45f, cid = tg.cid, team = tg.team }); return; }
            Hurt(tg, dmg, false);
            var rf = Sk(tg, "reflect"); if (rf != null && e.alive && e.range < 2f) Hurt(e, dmg * rf.a, true);
        }
        void SkillHit(Ent e, Ent tg, float dmg)
        {
            for (int q = 0; q < 2; q++)
            {
                var s = q == 0 ? e.sk7 : e.sk11; if (s == null) continue;
                bool nth = s.a >= 1 && e.skN % (int)Math.Max(1, s.a) == 0;
                switch (s.k)
                {
                    case "slow": if (tg.alive && !tg.IsTower) tg.slowT = Math.Max(tg.slowT, s.a); break;
                    case "burn": if (tg.alive) { tg.burnT = Math.Max(tg.burnT, s.a); } break;
                    case "leech": if (e.alive) e.hp = Math.Min(e.maxHp, e.hp + dmg * s.a); break;
                    case "nstun": if (nth && tg.alive && (!tg.IsTower || e.cid == "kavus")) { tg.holdT = Math.Max(tg.holdT, s.b); Fx(new FxEv { k = FxKind.Skill, x = tg.x, y = tg.y, r = .8f, t = s.b, cid = "stun", team = e.team }); } break;
                    case "nsmash": if (nth) { Fx(new FxEv { k = FxKind.Skill, x = tg.x, y = tg.y, r = s.b, t = .5f, cid = "smash", team = e.team }); Area(e.team, tg.x, tg.y, s.b, dmg * .6f, .5f, false); } break;
                    case "knock": if (nth && tg.alive && tg.IsTroop) { float d = Math.Max(.01f, Dist(e, tg)); Push(tg, (tg.x - e.x) / d * s.b, (tg.y - e.y) / d * s.b); Fx(new FxEv { k = FxKind.Skill, x = tg.x, y = tg.y, r = 1, t = .4f, cid = "knock", team = e.team }); } break;
                    case "chain": if (nth) { var o2 = ents.FirstOrDefault(o => o != tg && Valid(e, o) && Dist(o, tg) < 2f); if (o2 != null) { Fx(new FxEv { k = FxKind.Skill, x = o2.x, y = o2.y, r = .8f, t = .35f, cid = "smash", team = e.team }); Hurt(o2, dmg * s.b, false); } } break;
                    case "killheal": if (!tg.alive && e.alive) { e.hp = Math.Min(e.maxHp, e.hp + e.maxHp * s.a); Fx(new FxEv { k = FxKind.Skill, x = e.x, y = e.y, r = 1, t = .5f, cid = "leech", team = e.team }); } break;
                    case "killhaste": if (!tg.alive && e.alive) { e.buffT = Math.Max(e.buffT, s.a); Fx(new FxEv { k = FxKind.Skill, x = e.x, y = e.y, r = 1, t = .5f, cid = "haste", team = e.team }); } break;
                }
            }
        }
        // هل دادن بدون افتادن در رود
        void Push(Ent o, float dx, float dy)
        {
            float nx = Clamp(o.x + dx, .4f, W - .4f), ny = Clamp(o.y + dy, .4f, H - .4f);
            if (!o.fly && ny > R0 && ny < R1 && !OnBridge(nx)) ny = o.y <= 16 ? Math.Min(o.y, R0) : Math.Max(o.y, R1);
            o.x = nx; o.y = ny;
        }

        void Kill(Ent e)
        {
            if (!e.alive) return; e.alive = false;
            { var ds = Sk(e, "death"); if (ds != null) { Fx(new FxEv { k = FxKind.Skill, x = e.x, y = e.y, r = ds.a, t = .5f, cid = "deathblast", team = e.team }); Area(e.team, e.x, e.y, ds.a, Math.Max(60 * e.m, e.dmg * ds.b), .3f, false); } }
            Fx(new FxEv { k = FxKind.Puff, x = e.x, y = e.y, t = 0.4f, r = e.radius, tower = e.IsTower, team = e.team });
            int opp = 1 - e.team;
            if (e.IsTower)
            {
                if (e.sub == "king") { crowns[opp] = 3; End(opp); }
                else
                {
                    crowns[opp]++; teams[opp].pocket[e.lane] = true;
                    if (cfg.sudden) { End(opp); return; }
                    var k = ents.FirstOrDefault(z => z.sub == "king" && z.team == e.team && z.alive); if (k != null) k.active = true;
                }
            }
            if (e.cid == "separdar") { Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = 2f, t = 0.4f, color = "#9fb3e6", cid = "separdar" }); Area(e.team, e.x, e.y, 2f, 150 * e.m, 0.3f, true); }
            if (e.cid == "piyadegan") foreach (var o in ents) if (o.alive && o.team == e.team && o.cid == "piyadegan" && Dist(o, e) < 3.5f) o.buffT = 2.5f;   // خشم یاران
            if (e.cid == "kavus") { Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = 2f, t = 0.45f, color = "#ffb347", cid = "kavus" }); Area(e.team, e.x, e.y, 2f, 180 * e.m, 0.4f, false); }   // سقوط تخت: آوار روی سر دشمنان
            if (e.cid == "divsepid")
            {
                Extra(e.team, "divcheh", e.x - 0.5f, e.y, 450, 60, 1.2f, 1.0f, 0.8f, TG.Ground, 0.5f);
                Extra(e.team, "divcheh", e.x + 0.5f, e.y, 450, 60, 1.2f, 1.0f, 0.8f, TG.Ground, 0.5f);
            }
        }

        void End(int w) { over = true; winner = w; }
        // قانون کلش: پایان وقت اضافه بدون شکستن برج → برجی که کم‌جان‌ترین است می‌بازد
        public float WeakestTower(int t) { float m = float.MaxValue; foreach (var e in ents) if (e.IsTower && e.team == t && e.alive && e.hp < m) m = e.hp; return m; }
        public float TowerHp(int t) => ents.Where(e => e.IsTower && e.team == t && e.alive).Sum(e => e.hp / e.maxHp);

        // فاصله‌ی واقعی راه: نیروی زمینی برای رسیدن به آن سوی رود باید از پل بگذرد
        float PD(Ent e, Ent o)
        {
            if (e.fly || e.jump) return Dist(e, o);
            int us = e.y < R0 ? 0 : e.y > R1 ? 1 : 2, ts = o.y < R0 ? 0 : o.y > R1 ? 1 : 2;
            if (us == ts || us == 2 || ts == 2) return Dist(e, o);
            float ny = us == 0 ? R0 : R1, fy = us == 0 ? R1 : R0, b = 1e9f;
            foreach (var bx in BR) b = Math.Min(b, Hyp(e.x - bx, e.y - ny) + 4 + Hyp(o.x - bx, o.y - fy));
            return b;
        }
        Ent Pick(Ent e)
        {
            Ent best = null; float bd = 1e9f;
            if (e.tg != TG.Building)
            {
                foreach (var o in ents)
                {
                    if (!o.IsTroop || !Valid(e, o)) continue; float d = Dist(e, o); if (d >= 6) continue;
                    // آن سوی رود را فقط اگر در بُرد باشد یا راهِ پل کوتاه باشد دنبال کن
                    if (d > e.range + o.radius) { float pd = PD(e, o); if (pd > 9.5f) continue; d = pd; }
                    if (o.hp < o.maxHp * .3f) d -= .7f;                       // دشمن زخمی را زودتر تمام کن
                    if (o.target == e) d -= .5f;                              // پاسخ به کسی که به خودش حمله کرده
                    if (d < bd) { bd = d; best = o; }
                }
                if (best != null) return best;
            }
            bd = 1e9f;
            // ساختمان و برج: هر کدام که زودتر سر راه است؛ ساختمانِ جلوی برج همیشه پیش از برج
            foreach (var o in ents) { if (o.IsTroop || !Valid(e, o)) continue; float d = PD(e, o) - o.radius; if (o.kind == "building") d -= 2.5f; if (d < bd) { bd = d; best = o; } }
            return best;
        }

        // مسیر: عبور از رود فقط از روی پل و از وسط آن (پرنده‌ها و رخش آزادند)
        void Path(Ent e, Ent tg, out float px, out float py)
        {
            if (e.fly || e.jump) { px = tg.x; py = tg.y; return; }
            int us = e.y < R0 ? 0 : e.y > R1 ? 1 : 2, ts = tg.y < R0 ? 0 : tg.y > R1 ? 1 : 2;
            // هدف یا خودِ نیرو روی پل است و هر دو نزدیک همان پل‌اند: مستقیم برو (وگرنه نیرو لب پل جلو-عقب می‌رود و ضربه نمی‌زند)
            if ((us == 2 || ts == 2) && Math.Abs(e.x - tg.x) < 2.2f) { e.br = -1; px = tg.x; py = tg.y; return; }
            if (ts == 2) ts = tg.y < 16 ? 0 : 1;
            // پلی را انتخاب کن که مجموع مسیر (تا پل + از پل تا هدف) کوتاه‌تر باشد
            // پل یک‌بار انتخاب می‌شود و تا عبور کامل ثابت می‌ماند (بدون رفت‌وبرگشت چپ و راست)
            if (us == ts) { e.br = -1; px = tg.x; py = tg.y; return; }
            if (e.br < 0) e.br = (Math.Abs(e.x - BR[0]) + Math.Abs(BR[0] - tg.x)) <= (Math.Abs(e.x - BR[1]) + Math.Abs(BR[1] - tg.x)) ? 0 : 1;
            float bx = BR[e.br];
            if (us == 2) { bx = Math.Abs(e.x - BR[0]) < Math.Abs(e.x - BR[1]) ? BR[0] : BR[1]; px = Clamp(e.x, bx - .8f, bx + .8f); py = ts == 0 ? R0 - 0.9f : R1 + 0.9f; return; }
            if (Math.Abs(e.x - bx) > 0.85f)
            {
                // اول هم‌راستای وسط پل شو (کمی عقب‌تر از لب رود)، بعد مستقیم عبور کن
                px = bx; py = us == 0 ? Math.Max(e.y, R0 - 1.1f) : Math.Min(e.y, R1 + 1.1f); return;
            }
            px = Clamp(e.x, bx - .8f, bx + .8f); py = us == 0 ? R1 + 0.9f : R0 - 0.9f;   // همه از وسط پل نمی‌روند؛ وگرنه دو نیروی کنار هم یکدیگر را نگه می‌داشتند
        }

        // دور زدن برج و ساختمان، و رهایی از گیر کردن پشت یار یا مانع
        void Steer(Ent e, Ent tg, ref float px, ref float py, float dt)
        {
            if (e.fly) return;
            // گیر افتادن: اگر نیم ثانیه تقریباً جابه‌جا نشد، کمی به پهلو می‌رود
            e.stuckT += dt;
            if (e.stuckT >= .5f) { float mv = Hyp(e.x - e.lx, e.y - e.ly); if (mv < e.speed * .5f * .3f && e.slowT <= 0) { e.sideT = .55f; e.sideDir = -e.sideDir; } e.lx = e.x; e.ly = e.y; e.stuckT = 0; }
            float dx = px - e.x, dy = py - e.y, L = Hyp(dx, dy); if (L < .05f) return;
            Ent ob = null; float bt = 1e9f;
            foreach (var o in ents)
            {
                if (!o.alive || o.IsTroop || o == tg) continue;
                float R = o.radius * .95f + e.radius * .3f + .12f, ox = o.x - e.x, oy = o.y - e.y;
                float t = (ox * dx + oy * dy) / L; if (t <= 0 || t > L + R || t > 5f) continue;
                float pd = Math.Abs(ox * dy - oy * dx) / L; if (pd < R && t < bt) { bt = t; ob = o; }
            }
            if (ob != null)
            {
                float R = ob.radius * .95f + e.radius * .3f + .35f, ux = dx / L, uy = dy / L, ox = ob.x - e.x, oy = ob.y - e.y;
                if (e.obs != ob.id)
                {
                    e.obs = ob.id; e.obsSide = ox * uy - oy * ux > 0 ? 1 : -1;   // از سمتی برو که انحراف کمتری دارد
                    if (ob.x - R < .4f) e.obsSide = Math.Sign(-uy) >= 0 ? -1 : 1; else if (ob.x + R > W - .4f) e.obsSide = Math.Sign(-uy) >= 0 ? 1 : -1;
                }
                // نقطه‌ی مماس کنار مانع
                float od = Math.Max(.01f, Hyp(ox, oy)), nx = ox / od, ny = oy / od;
                if (od <= R + .05f) { px = e.x + (-ny * e.obsSide * -1) * 1f - nx * .25f; py = e.y + (nx * e.obsSide * -1) * 1f - ny * .25f; }
                else { float sa = Math.Min(.98f, R / od), ca = (float)Math.Sqrt(1 - sa * sa), sg = -e.obsSide; px = e.x + (nx * ca - ny * sa * sg) * od * ca; py = e.y + (ny * ca + nx * sa * sg) * od * ca; }
                px = Clamp(px, .4f, W - .4f); py = Clamp(py, .4f, H - .4f);
            }
            else e.obs = -1;
            if (e.sideT > 0)
            {
                e.sideT -= dt; float ex = px - e.x, ey = py - e.y, l2 = Math.Max(.01f, Hyp(ex, ey)); ex /= l2; ey /= l2;
                if (e.y < R0 - .3f || e.y > R1 + .3f) { px = Clamp(e.x + ex * .5f - ey * e.sideDir, .4f, W - .4f); py = Clamp(e.y + ey * .5f + ex * e.sideDir, .4f, H - .4f); }
            }
        }
        // رقص رزمی: در فاصله‌ی دو ضربه، پهلوان دور حریف جابه‌جا می‌شود، نیم‌گامی پس می‌کشد و دوباره یورش می‌برد
        void Dance(Ent e, Ent tg, float dt)
        {
            if (!tg.IsTroop || e.fly || e.jump || e.speed <= 0 || e.holdT > 0 || e.cid == "atashpare" || e.cid == "gorgan") return;
            if (e.y > R0 - .8f && e.y < R1 + .8f) return;
            float dx = tg.x - e.x, dy = tg.y - e.y, d = Hyp(dx, dy); if (d < .05f) return; dx /= d; dy /= d;
            int beat = (int)(e.age * 1.1f) + e.id * 5, md = beat % 4; float sp = Math.Min(e.speed, 1.2f), side = 0, fwd = 0;
            if (e.range < 2f)
            {
                if (e.atk < .3f) { if (d - tg.radius > e.range * .55f) fwd = .7f; }           // پیش از ضربه: گام یورش
                else if (md == 0) side = .55f; else if (md == 2) side = -.55f; else if (md == 3 && d - tg.radius < e.range * .8f) fwd = -.4f;   // فریب: نیم‌گام پس
            }
            else
            {   // دوربُرد: اگر دشمن تن‌به‌تن نزدیک شد، در حال آماده‌سازی تیر پس می‌نشیند
                if (tg.range < 2f && d < 2.4f && e.atk > .25f) fwd = -.45f; else if (md == 1) side = .3f; else if (md == 3) side = -.3f;
            }
            if (side == 0 && fwd == 0) return;
            float mx = (dx * fwd - dy * side) * sp * dt, my = (dy * fwd + dx * side) * sp * dt, ny = e.y + my;
            if (Math.Abs(ny - 16) < 2.6f) return;
            float nd = Hyp(tg.x - e.x - mx, tg.y - ny) - tg.radius; if (nd > e.range * .97f && fwd <= 0) return;
            foreach (var o in ents) if (o.alive && !o.IsTroop && Hyp(o.x - e.x - mx, o.y - ny) < o.radius * .95f + e.radius * .3f + .05f) return;
            e.x = Clamp(e.x + mx, .3f, W - .3f); e.y = Clamp(ny, .3f, H - .3f);
        }

        float Move(Ent e, float tx, float ty, float dt)
        {
            float sp = e.speed * (e.buffT > 0 ? 1.35f : 1) * (e.slowT > 0 ? 0.6f : 1) * (e.charged ? 1.8f : 1);
            if (e.lvl >= 5) sp *= 1.08f;   // سطح ۵ «تیزپا»: ۸٪ تندتر
            float dx = tx - e.x, dy = ty - e.y, d = Hyp(dx, dy); if (d < 1e-6f) return 0;
            float st = Math.Min(sp * dt, d); float nx = e.x + dx / d * st, ny = e.y + dy / d * st;
            if (!e.fly && !e.jump)
            {
                if (ny > R0 && ny < R1)
                {
                    float bx = Math.Abs(nx - BR[0]) < Math.Abs(nx - BR[1]) ? BR[0] : BR[1];
                    if (Math.Abs(nx - bx) > 0.95f) { ny = e.y <= R0 ? Math.Min(e.y, R0) : e.y >= R1 ? Math.Max(e.y, R1) : e.y; }
                    else nx = Clamp(nx, bx - .85f, bx + .85f);   // از لبه‌ی پل بیرون نزن؛ لازم نیست همه از وسط بروند
                }
            }
            e.x = Clamp(nx, 0.3f, W - 0.3f); e.y = Clamp(ny, 0.3f, H - 0.3f); return st;
        }

        void Hit(Ent e, Ent tg)
        {
            float dmg = e.dmg; e.skN++;
            var ex = Sk(e, "exec"); if (ex != null && tg.hp < tg.maxHp * .3f) dmg *= ex.a;
            if (e.lvl >= 9 && !e.IsTower && ++e.hitN % 3 == 0) dmg *= 1.6f;   // سطح ۹ «زخم کاری»: هر ضربه‌ی سوم ۶۰٪ قوی‌تر
            int prevT = e.lastTid;
            if (e.firstDouble && prevT != tg.id) dmg *= 2;
            e.lastTid = tg.id;
            try { HitCore(e, tg, dmg, prevT); } finally { SkillHit(e, tg, dmg); }
        }
        void HitCore(Ent e, Ent tg, float dmg, int prevT)
        {
            // قدرت‌ها: اژدها (آتش فزاینده)، فرامرز (تیر شکافنده)، اکوان (لرزه و کندی)
            if (e.cid == "ezhdeha") { e.hits = prevT == tg.id ? Math.Min(e.hits + 1, 6) : 0; dmg *= 1 + 0.2f * e.hits; }
            if (e.cid == "faramarz")
            {
                e.hits++;
                if (e.hits % 4 == 0)
                {
                    dmg *= 1.6f; Fx(new FxEv { k = FxKind.Ring, x = tg.x, y = tg.y, r = 1.2f, t = 0.3f, color = "#ffd34a", cid = "faramarz" });
                    var pr = ents.FirstOrDefault(o => o != tg && Valid(e, o) && Dist(o, tg) < 1.8f); if (pr != null) Hurt(pr, dmg, false);
                }
            }
            if (e.cid == "akvan") foreach (var o in ents) if (o.alive && o.team != e.team && o.IsTroop && Dist(o, tg) <= e.splash + 0.5f) o.slowT = 1.5f;
            if (e.charged) { dmg *= 2; e.charged = false; e.chargeDist = 0; }
            if (e.cid == "rostam")
            {
                e.hits++;
                if (e.hits % 7 == 0) { Fx(new FxEv { k = FxKind.Ring, x = tg.x, y = tg.y, r = 2.5f, t = 0.4f, color = "#b3262e", cid = "rostam" }); Area(e.team, tg.x, tg.y, 2.5f, e.dmg * 3, 1, false); return; }
            }
            if (e.cid == "atashpare") { Area(e.team, e.x, e.y, 1.3f, dmg, 1, false); e.alive = false; Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = 1.3f, t = 0.3f, color = "#ff6a1a", cid = "atashpare" }); return; }
            if (e.range > 1.8f) Fx(new FxEv { k = FxKind.Line, x = e.x, y = e.y, x2 = tg.x, y2 = tg.y, t = e.ttype == 1 ? 0.6f : e.ttype == 2 ? 0.22f : 0.34f, cid = e.ttype == 1 ? "manjaniq_t" : e.ttype == 2 ? "tondtir" : e.cid, tower = e.IsTower, team = e.team, color = e.team == 0 ? "#ffffff" : "#ffd0d0" });
            if (e.cid == "bijan") { Area(e.team, e.x, e.y, e.splash + e.radius, dmg, 1, false); return; }   // چرخش دور خود، مثل والکری
            if (e.splash > 0) { Area(e.team, tg.x, tg.y, e.splash, dmg, 1, false); return; }
            Strike(e, tg, dmg);
            if (e.cid == "gorgan" && !tg.alive) e.buffT = 3f;   // تشنه‌ی خون: پس از هر کشتن، تند و تیز می‌شود
            // واکنش به حمله: نیرویی که در حال رفتن به سمت ساختمان است و مورد حمله قرار می‌گیرد، به مهاجم واکنش نشان می‌دهد
            if (tg.IsTroop && e.IsTroop && tg.alive && tg.tg != TG.Building && (tg.target == null || !tg.target.IsTroop) && Dist(tg, e) < 8f && Valid(tg, e)) { tg.target = e; tg.retarget = 1.2f; }
            if (e.cid == "zahhak")
            {
                Poison(tg, 4, POISON_DPS * e.m);
                var o2 = ents.FirstOrDefault(o => o != tg && Valid(e, o) && Dist(o, tg) < 1.6f);
                if (o2 != null) { Hurt(o2, dmg, false); Poison(o2, 4, POISON_DPS * e.m); }
            }
        }

        void Specials(Ent e, float dt)
        {
            e.age += dt;
            if (!e.landed) { e.landed = true; e.lx = e.x; e.ly = e.y; e.sideDir = e.id % 2 == 0 ? 1 : -1; var sh = Sk(e, "shock"); if (sh != null) { Fx(new FxEv { k = FxKind.Skill, x = e.x, y = e.y, r = sh.a, t = .5f, cid = "smash", team = e.team }); Area(e.team, e.x, e.y, sh.a, e.dmg * sh.b, .3f, true); } }
            { var au = Sk(e, "aura"); if (au != null) { e.timer -= dt; if (e.timer <= 0) { e.timer = 1.5f; foreach (var o in ents) if (o.alive && o.team == e.team && o.IsTroop && o != e && Dist(o, e) <= au.b) o.hp = Math.Min(o.maxHp, o.hp + au.a * e.m); Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = au.b, t = 0.3f, color = "#3fe0a0", cid = "heal" }); } } }
            void heal(float amt, float r) { foreach (var o in ents) if (o.alive && o.team == e.team && o.IsTroop && o != e && Dist(o, e) <= r) o.hp = Math.Min(o.maxHp, o.hp + amt); }
            switch (e.cid)
            {
                case "kaveh":   // کوبش سندان هنگام ورود
                    if (!e.fired) { e.fired = true; Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = 2.2f, t = 0.4f, color = "#d9d9d9", cid = "kaveh" }); Area(e.team, e.x, e.y, 2.2f, e.dmg * 1.5f, 0.3f, true); }
                    break;
                case "manijeh":
                case "simorgh":
                    e.timer -= dt; if (e.timer <= 0) { e.timer = 1.5f; heal((e.cid == "manijeh" ? 60 : 40) * e.m, 3); Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = 3, t = 0.3f, color = "#3fe0a0", cid = "heal" }); }
                    break;
                case "afrasiab":
                    e.timer -= dt; if (e.timer <= 0) { e.timer = 10; Extra(e.team, "turani", e.x - 0.7f, e.y, 200, 40, 1.0f, 1.2f, 0.8f, TG.Ground, 0.35f); Extra(e.team, "turani", e.x + 0.7f, e.y, 200, 40, 1.0f, 1.2f, 0.8f, TG.Ground, 0.35f); }
                    break;
                case "arash":
                    if (!e.fired && e.age >= 8)
                    {
                        Ent best = null;
                        foreach (var o in ents) if (o.alive && o.team != e.team && !o.IsTroop && !(o.hidden && !o.revealed) && (best == null || o.hp < best.hp)) best = o;
                        if (best != null) { e.fired = true; Fx(new FxEv { k = FxKind.Line, x = e.x, y = e.y, x2 = best.x, y2 = best.y, t = 0.5f, color = "#ffd34a", w = 5, cid = "arash_shot", team = e.team }); Hurt(best, 560 * e.m, true); e.alive = false; Fx(new FxEv { k = FxKind.Puff, x = e.x, y = e.y, t = 0.4f, r = e.radius, team = e.team }); }
                    }
                    break;
                case "karvansara":
                    e.timer -= dt; if (e.timer <= 0) { e.timer = 4.5f; Extra(e.team, "nizedar", e.x, e.y + (e.team == 0 ? -1.5f : 1.5f), 55, 26, 1.4f, 1.5f, 5, TG.GroundAir, 0.35f); }
                    break;
                case "atashkadeh":
                    e.timer -= dt; if (e.timer <= 0) { e.timer = 9; teams[e.team].farr = Math.Min(10, teams[e.team].farr + 1); Fx(new FxEv { k = FxKind.Ring, x = e.x, y = e.y, r = 1.5f, t = 0.4f, color = "#c070ff", cid = "elixir", team = e.team }); }
                    break;
            }
        }


        // برخورد نرم: نیروها درهم نمی‌روند؛ سنگین‌ترها کمتر عقب می‌روند، ساختمان و برج ثابت‌اند
        void Separate()
        {
            for (int it = 0; it < 2; it++)
                for (int i = 0; i < ents.Count; i++)
                {
                    var a = ents[i]; if (!a.alive || a.deployT > 0) continue;
                    for (int j = i + 1; j < ents.Count; j++)
                    {
                        var b = ents[j]; if (!b.alive || b.deployT > 0) continue;
                        if (!a.IsTroop && !b.IsTroop) continue;
                        if (a.fly != b.fly) continue;
                        float dx = b.x - a.x, dy = b.y - a.y, d2 = dx * dx + dy * dy, rr = (a.radius + b.radius) * (a.IsTroop && b.IsTroop ? 0.85f : 0.95f);
                        if (d2 >= rr * rr) continue;
                        float d = (float)Math.Sqrt(d2);
                        if (d < 1e-4f) { dx = ((i + j) % 2 == 0 ? 1 : -1) * 0.01f; dy = 0.005f; d = 0.0112f; }
                        float pen = rr - d, nx = dx / d, ny = dy / d;
                        float wa = a.IsTroop ? 1f / Math.Max(60f, Math.Min(a.maxHp, 4000f)) : 0, wb = b.IsTroop ? 1f / Math.Max(60f, Math.Min(b.maxHp, 4000f)) : 0;
                        if (a.holdT > 0 || a.frozen) wa = 0; if (b.holdT > 0 || b.frozen) wb = 0;
                        float ws = wa + wb; if (ws <= 0) continue;
                        pen = Math.Min(pen, 0.25f);
                        a.x = Clamp(a.x - nx * pen * wa / ws, 0.3f, W - 0.3f); a.y = Clamp(a.y - ny * pen * wa / ws, 0.3f, H - 0.3f);
                        b.x = Clamp(b.x + nx * pen * wb / ws, 0.3f, W - 0.3f); b.y = Clamp(b.y + ny * pen * wb / ws, 0.3f, H - 0.3f);
                    }
                }
        }

        void UpdEnt(Ent e, float dt)
        {
            if (!e.alive) return;
            if (e.deployT > 0) { e.deployT -= dt; return; }
            if (e.holdT > 0) { e.holdT -= dt; if (e.holdT <= 0) e.frozen = false; return; }   // میدان آزمون: هر موج چند ثانیه می‌ایستد تا دیده شود
            if (e.life > 0) { e.hp -= e.maxHp / e.life * dt; if (e.hp <= 0) { Kill(e); return; } }
            if (e.poisonT > 0) { e.poisonT -= dt; Hurt(e, e.poisonD * dt, true); if (!e.alive) return; if (e.poisonT <= 0) e.poisonD = 0; }
            if (cfg.rage && e.IsTroop && e.buffT < .3f) e.buffT = .3f;
            if (e.buffT > 0) e.buffT -= dt;
            if (e.slowT > 0) e.slowT -= dt;
            if (e.invT > 0) e.invT -= dt;
            if (e.evadeCd > 0) e.evadeCd -= dt;
            if (e.burnT > 0) { e.burnT -= dt; Hurt(e, (e.IsTower ? 8 : 18) * dt * Math.Max(1, e.m), true); if (!e.alive) return; }
            Specials(e, dt); if (!e.alive) return;
            if (e.IsTower && !e.active) return;
            float rate = (e.buffT > 0 ? 1.35f : 1) * (e.slowT > 0 ? 0.7f : 1);
            if (e.lvl >= 13 && e.IsTroop && e.hp < e.maxHp * .3f) rate *= 1.25f;   // سطح ۱۳ «خشم واپسین»: زیر ۳۰٪ جان، ۲۵٪ تندضربه‌تر
            if (e.cid == "manijeh")
            {
                Ent f = null; float fd = 1e9f;
                foreach (var o in ents) if (o.alive && o.team == e.team && o.IsTroop && o != e && o.cid != "manijeh") { float d = Dist(o, e); if (d < fd) { fd = d; f = o; } }
                if (f != null && fd > 1.8f) { Path(e, f, out var px, out var py); Steer(e, f, ref px, ref py, dt); Move(e, px, py, dt); }
                else if (f == null)
                {
                    // بدون یار: مثل بقیه‌ی نیروها به‌سوی نزدیک‌ترین برج دشمن می‌رود (نه این‌که سر جایش بماند)
                    Ent tw = null; float td = 1e9f;
                    foreach (var o in ents) if (o.alive && o.team != e.team && (o.IsTower || o.kind == "building")) { float d = Dist(o, e); if (d < td) { td = d; tw = o; } }
                    if (tw != null && td > tw.radius + 1.2f) { Path(e, tw, out var px, out var py); Steer(e, tw, ref px, ref py, dt); Move(e, px, py, dt); }
                }
                return;
            }
            if (e.dmg <= 0 && e.tg == TG.None) return;
            if (e.IsTroop)
            {
                e.retarget -= dt;
                if (e.target == null || !Valid(e, e.target)) { e.target = Pick(e); e.retarget = 0.4f; }
                else if (e.retarget <= 0)
                {
                    // پایداری هدف: درگیری با یک نیرو را تا وقتی نزدیک است رها نکن (جلوگیری از رفت‌وبرگشت)
                    bool keep = e.target.IsTroop && e.tg != TG.Building && Dist(e, e.target) < 7.5f;
                    if (!keep)
                    {
                        var np = Pick(e);
                        // برج را رها کن اگر ساختمانی سر راه گذاشته شد؛ ولی وقتی مشغول کوبیدن هدف است، هدف سازه‌ای عوض نمی‌شود
                        bool busy = !e.target.IsTroop && Dist(e, e.target) - e.target.radius <= e.range + .05f;
                        if (np != null && !(busy && !np.IsTroop)) e.target = np;
                    }
                    e.retarget = 0.4f;
                }
            }
            else
            {
                Ent best = null; float bd = 1e9f;
                foreach (var o in ents) { if (!Valid(e, o)) continue; float d = Dist(e, o) - o.radius; if (d <= e.range && d >= e.minRange && d < bd) { bd = d; best = o; } }
                e.target = best; if (e.hidden && best != null) e.revealed = true;
                if (e.hidden && !e.revealed) foreach (var o in ents) if (o.alive && o.team != e.team && Dist(o, e) <= e.range) e.revealed = true;
            }
            var tg = e.target; if (tg == null) { e.atk = Math.Max(0.2f, e.atk); return; }
            float dd = Dist(e, tg) - tg.radius;
            if (dd <= e.range + 0.05f)
            {
                e.atk -= dt * rate;
                if (e.atk <= 0)
                {
                    e.atk = e.hit;
                    if (e.IsTower) Hit(e, tg);
                    else { var tt = tg; float wu = e.cid == "atashpare" ? 0f : Math.Min(1.4f, Math.Max(0.45f, e.hit * .9f)) * 0.45f; /* آتش‌پاره بی‌درنگ منفجر می‌شود */ pending.Add(new Pending { t = wu, fn = () => { if (e.alive && tt.alive && Valid(e, tt)) Hit(e, tt); } });
                        var db = Sk(e, "double"); if (db != null && (e.skN + 1) % (int)db.a == 0) pending.Add(new Pending { t = wu + .22f, fn = () => { if (e.alive && tt.alive && Valid(e, tt)) { int kn = e.skN; Hit(e, tt); e.skN = kn; } } }); }
                }
                if (e.IsTroop) { e.chargeDist = 0; e.stuckT = 0; e.lx = e.x; e.ly = e.y; Dance(e, tg, dt); }
            }
            else if (e.IsTroop)
            {
                e.atk = Math.Max(e.atk, 0.12f);
                Path(e, tg, out var px, out var py); Steer(e, tg, ref px, ref py, dt); float st = Move(e, px, py, dt);
                if (e.cid == "sohrab") { e.chargeDist += st; if (e.chargeDist >= 3) e.charged = true; }
            }
        }

        // هوش مصنوعی حریف: دفاع در برابر تهدید، وگرنه حمله با کارت‌های گران
        void TickAI(int t, float dt)
        {
            var T = actor ?? teams[t]; T.aiCd -= dt; if (T.aiCd > 0) return; T.aiCd = 0.7f + Rand() * 1.0f;
            // قابلیت قهرمان‌ها وقتی واقعاً به کار می‌آید
            foreach (var hid in HEROES)
            {
                if (!CanAbility(t, hid)) continue;
                var h = ents.First(e => e.alive && e.team == t && e.cid == hid && e.deployT <= 0);
                int foes = ents.Count(e => e.alive && e.team != t && !e.IsTower && Dist(e, h) < 3.2f);
                bool use = hid == "rostam" ? foes >= 2 || (foes >= 1 && h.hp < h.maxHp * .6f)
                         : hid == "esfandiyar" ? h.hp < h.maxHp * .5f && foes >= 1
                         : ents.Where(e => e.alive && e.team == t && e.IsTroop).Sum(e => e.maxHp - e.hp) > 900;
                if (use && Rand() < 0.8f) { Play(t, 10 + Array.IndexOf(HEROES, hid), 0, 0); return; }
            }
            var opts = T.hand.Select((id, i) => new { id, i, c = cards[id] }).Where(o => o.c.cost <= T.farr).ToList();
            if (opts.Count == 0) return;
            // نوشدارو: روی گروهی از نیروهای خودی که جانشان کم شده
            var heal = opts.FirstOrDefault(o => o.c.id == "nushdaru");
            if (heal != null)
            {
                var hurt = ents.Where(e => e.alive && e.team == t && e.IsTroop && e.hp < e.maxHp * .55f).ToList();
                var hc = hurt.OrderByDescending(e => hurt.Count(z => Dist(z, e) < 3)).FirstOrDefault();
                if (hc != null && hurt.Count(z => Dist(z, hc) < 3) >= 2 && Rand() < 0.7f) { Play(t, heal.i, hc.x, hc.y); return; }
            }
            opts = opts.Where(o => o.c.id != "nushdaru").ToList(); if (opts.Count == 0) return;
            if (!(AIv1 || (t == 1 && AIv1Team1)))
            {
            // ---------------- ربات نسل دوم: دفاع با کارتِ ضد، طلسمِ باارزش، فشار روی برج ضعیف‌تر، نشت نکردن فر
            float sgn = t == 0 ? 1 : -1;                                   // جهت «عقب» برای تیم t (تیم ۰ پایین است)
            float homeY(float d) => t == 0 ? Math.Min(H - 1.2f, R1 + d) : Math.Max(1.2f, R0 - d);
            bool inMine(Ent e) => t == 0 ? e.y >= R0 - AImargin : e.y <= R1 + AImargin;
            void place2(float x, float y, out float px, out float py) { px = Clamp(x, 1, 17); py = Clamp(y, t == 1 ? 1.5f : R1 + 0.4f, t == 1 ? R0 - 0.4f : H - 1.5f); }
            CardDef Def(Ent e) => e.cid != null && cards.TryGetValue(e.cid, out var cd) ? cd : null;
            bool hitsAir(CardDef c) => c.targets == "زمین و هوا" || c.targets == "همه";
            bool splashy(CardDef c) => SPLASH.ContainsKey(c.id);
            float lvlM = (float)Math.Pow(1.1, Math.Max(0, T.level - 1));
            var threats2 = ents.Where(e => e.alive && e.team != t && e.IsTroop && inMine(e) && !(e.hidden && !e.revealed)).ToList();
            float qx2, qy2;
            // ۱) طلسم: بیشترین ارزش روی انبوه دشمن (یا برج کم‌جان)
            var spellOpts = opts.Where(o => o.c.IsSpell && o.c.id != "derafsh" && o.c.id != "nushdaru").ToList();
            foreach (var so in spellOpts)
            {
                float r = so.c.id == "tirbaran" ? 4 : so.c.id == "azargoshasp" ? 2.5f : so.c.id == "damavand" ? 3 : so.c.id == "zahr" ? 3.5f : so.c.id == "tondar" ? 3.5f : so.c.id == "gerdbad" ? 5.5f : so.c.id == "gurzgavsar" ? 1.6f : 2.5f;
                float per = so.c.dmg * lvlM; Ent bestC = null; float bestV = 0;
                foreach (var cand in ents.Where(e => e.alive && e.team != t && (e.IsTroop || e.kind == "building")))
                {
                    var hit = ents.Where(e => e.alive && e.team != t && !e.IsTower && Hyp(e.x - cand.x, e.y - cand.y) <= r).ToList();
                    if (so.c.id == "gurzgavsar") hit = hit.Where(e => !e.fly).ToList();
                    if (so.c.id == "tondar") hit = hit.OrderByDescending(e => e.hp).Take(3).ToList();
                    float v = hit.Sum(e => { var d = Def(e); float ec = d != null ? d.cost / (float)Math.Max(1, d.count) : 1f; float frac = Math.Min(1f, per / Math.Max(1f, e.hp)); return ec * frac * (frac >= 1 ? 1.4f : 1f); });
                    if (so.c.id == "damavand" || so.c.id == "gerdbad") v = hit.Count * 0.8f + hit.Sum(e => Def(e)?.cost ?? 1) * 0.15f;
                    // نزدیکی به برج دشمن یعنی ضربه به برج هم می‌خورد
                    var tw = ents.FirstOrDefault(e => e.alive && e.IsTower && e.team != t && Hyp(e.x - cand.x, e.y - cand.y) <= r + e.radius);
                    if (tw != null && so.c.id != "damavand" && so.c.id != "gerdbad") v += per * 0.3f / 400f;
                    if (v > bestV) { bestV = v; bestC = cand; }
                }
                float need = AIspell * so.c.cost * (T.farr >= 9 ? 0.7f : 1.0f);
                if (bestC != null && bestV >= need && Rand() < 0.85f)
                {
                    float sx = bestC.x, sy = bestC.y;
                    if (so.c.id == "gurzgavsar") { sx = bestC.x; sy = bestC.y + sgn * 3f; }
                    Play(t, so.i, sx, sy); return;
                }
                // طلسم برج‌کوب پایان بازی: برج کم‌جان دشمن
                var lowTw = ents.Where(e => e.alive && e.IsTower && e.team != t && e.active).OrderBy(e => e.hp).FirstOrDefault();
                if (lowTw != null && (so.c.id == "azargoshasp" || so.c.id == "tondar" || so.c.id == "zahr") && lowTw.hp <= per * 0.3f * (so.c.id == "zahr" ? 1 : 1) && Rand() < 0.9f) { Play(t, so.i, lowTw.x, lowTw.y); return; }
            }
            // ۲) دفاع: نزدیک‌ترین تهدید به برج‌های خودم، با بهترین کارتِ ضد
            if (threats2.Count > 0)
            {
                var th2 = threats2.OrderBy(e => t == 0 ? -e.y : e.y).First();
                var grp = threats2.Where(z => Dist(z, th2) < 3.5f).ToList();
                bool air = grp.Any(z => z.fly), swarm = grp.Count >= 3, tankBld = grp.Any(z => z.tg == TG.Building && z.maxHp > 1500 * lvlM * 0.8f);
                float grpHp = grp.Sum(z => z.hp);
                // تهدید کوچک (یک نیروی کم‌جان) را برج خودش جواب می‌دهد
                bool small = grp.Count <= 2 && grpHp < AIsmall * lvlM && !tankBld;
                if (!small || T.farr >= 8.5f)
                {
                    float Score(CardDef c)
                    {
                        if (c.IsSpell) return -1;
                        if (c.IsBuilding) { if (c.id == "atashkadeh" || c.id == "karvansara") return -1; if (air && c.id != "badgir" && c.id != "kamankhaneh") return -1; return tankBld ? 6 : 2; }
                        if (c.targets == "ساختمان" || c.targets == "متحدان") return -1;
                        if (air && !hitsAir(c)) return -1;
                        float s = 3;
                        if (swarm && (splashy(c) || c.count >= 3)) s += 4;
                        if (swarm && c.count == 1 && !splashy(c) && c.hp < 900) s -= 2;
                        if (tankBld) s += c.dmg / Math.Max(0.3f, c.hit) / 60f + (c.count >= 3 ? 2 : 0);
                        if (air && hitsAir(c)) s += 2;
                        if (c.range >= 4) s += 1;   // دوربرد پشت برج امن است
                        s -= Math.Max(0, c.cost - 4) * 0.6f;   // ارزان دفاع کن
                        return s;
                    }
                    var pick = opts.Select(o => new { o, s = Score(o.c) }).Where(p => p.s > 0).OrderByDescending(p => p.s).FirstOrDefault();
                    if (pick != null)
                    {
                        var c = pick.o.c;
                        if (c.IsBuilding) { place2(9, homeY(3.5f), out qx2, out qy2); }
                        else if (c.range >= 4) { place2(th2.x < 9 ? 3.5f : 14.5f, homeY(5.5f), out qx2, out qy2); }   // پشت برج کناری
                        else { place2(th2.x, th2.y + sgn * 2.2f, out qx2, out qy2); if (t == 0 ? qy2 < R1 + 0.5f : qy2 > R0 - 0.5f) place2(th2.x, homeY(1.5f), out qx2, out qy2); }
                        Play(t, pick.o.i, qx2, qy2); return;
                    }
                }
            }
            // ۳) ضدحمله: پشت نیروی خودیِ زنده‌ای که سمت حریف می‌رود، پشتیبان بفرست
            var mineTroops = ents.Where(e => e.alive && e.team == t && e.IsTroop).ToList();
            var lead2 = mineTroops.Where(e => t == 0 ? e.y <= R1 + 3 : e.y >= R0 - 3).OrderByDescending(e => e.maxHp).FirstOrDefault();
            var der = opts.FirstOrDefault(o => o.c.id == "derafsh");
            if (der != null && lead2 != null && mineTroops.Count(z => Dist(z, lead2) < 4) >= 3 && (t == 0 ? lead2.y < R0 : lead2.y > R1)) { Play(t, der.i, lead2.x, lead2.y); return; }
            if (lead2 != null && T.farr >= 4)
            {
                bool leadTank = lead2.maxHp >= 1500 * lvlM * 0.8f;
                var sup = opts.Where(o => o.c.IsTroop && o.c.targets != "متحدان" && o.c.cost <= T.farr && (leadTank ? o.c.targets != "ساختمان" : true))
                              .OrderByDescending(o => (leadTank ? o.c.range + o.c.dmg / Math.Max(.3f, o.c.hit) / 80f : o.c.hp / 500f) - o.c.cost * 0.3f).FirstOrDefault();
                if (sup != null && Rand() < AIsupport) { place2(lead2.x, t == 0 ? Math.Max(lead2.y + 2.5f, R1 + 0.5f) : Math.Min(lead2.y - 2.5f, R0 - 0.5f), out qx2, out qy2); Play(t, sup.i, qx2, qy2); return; }
            }
            // ۴) حمله‌ی تازه: با فر کافی، تانک پشت برج شاه در لاین برجِ ضعیف‌تر حریف
            var foeTw = ents.Where(e => e.alive && e.IsTower && e.team != t && e.sub != "king").ToList();
            float laneX = foeTw.Count == 0 ? 9 : foeTw.OrderBy(e => e.hp).First().x < 9 ? 3.5f : 14.5f;
            float foeFarr = teams[1 - t].farr;
            bool leak = T.farr >= 9.6f;
            bool go = leak || (T.farr >= AIgo && (foeFarr < 4 || Rand() < 0.35f)) || (T.farr >= 8.5f);
            if (!go) return;
            var tankO = opts.Where(o => o.c.IsTroop && o.c.targets != "متحدان" && (o.c.hp >= 1100 || o.c.targets == "ساختمان")).OrderByDescending(o => o.c.hp).FirstOrDefault();
            if (tankO != null && T.farr >= tankO.c.cost + (leak ? 0 : 1)) { place2(laneX, homeY(tankO.c.targets == "ساختمان" ? 9.5f : 7.5f), out qx2, out qy2); Play(t, tankO.i, qx2, qy2); return; }
            var eco = opts.FirstOrDefault(o => o.c.id == "atashkadeh");
            if (eco != null && threats2.Count == 0) { place2(9, homeY(4f), out qx2, out qy2); Play(t, eco.i, qx2, qy2); return; }
            var any = opts.Where(o => (o.c.IsTroop && o.c.targets != "متحدان") || (o.c.IsBuilding && o.c.id != "atashkadeh"))
                          .OrderBy(o => leak ? o.c.cost : -o.c.hp).FirstOrDefault();
            if (any == null) return;
            if (any.c.IsBuilding) { place2(9, homeY(4f), out qx2, out qy2); Play(t, any.i, qx2, qy2); return; }
            place2(laneX, homeY(any.c.range >= 4 ? 8.5f : 2.5f), out qx2, out qy2); Play(t, any.i, qx2, qy2);
            return;
            }
            bool myHalf(Ent e) => t == 1 ? e.y <= 15 : e.y >= 17;
            var threats = ents.Where(e => e.alive && e.team != t && e.IsTroop && myHalf(e)).ToList();
            var th = (t == 1 ? threats.OrderBy(a => a.y) : threats.OrderByDescending(a => a.y)).FirstOrDefault();
            void place(float x, float y, out float px, out float py) { px = Clamp(x, 1, 17); py = Clamp(y, t == 1 ? 2 : 20, t == 1 ? 12 : 30); }
            float qx, qy;
            if (th != null)
            {
                bool air = th.fly;
                var good = opts.Where(o => o.c.IsTroop ? (o.c.targets != "ساختمان" && o.c.targets != "متحدان" && (!air || o.c.targets == "زمین و هوا")) : (o.c.id == "kamankhaneh" && !air) || o.c.id == "badgir").ToList();
                int near = threats.Count(z => Dist(z, th) < 3);
                var spells = opts.Where(o => o.c.IsSpell && o.c.id != "derafsh" && o.c.id != "nushdaru" && near >= 3).ToList();
                if (spells.Count > 0 && Rand() < 0.6f) { Play(t, spells[0].i, th.x, th.y); return; }
                var o2 = (good.Count > 0 ? good : opts.Where(x => x.c.IsTroop).ToList()).FirstOrDefault(); if (o2 == null) return;
                place(th.x, th.y + (t == 1 ? -3 : 3), out qx, out qy); Play(t, o2.i, qx, qy); return;
            }
            // ضدحمله: اگر نیروی خودی از رود گذشته یا نزدیک پل است، پشتش نیرو بفرست
            var lead = ents.Where(e => e.alive && e.team == t && e.IsTroop && (t == 1 ? e.y >= 12 : e.y <= 20)).OrderByDescending(e => e.maxHp).FirstOrDefault();
            if (lead != null && T.farr >= 4 && Rand() < 0.7f)
            {
                var sup = opts.Where(o => o.c.IsTroop && o.c.targets != "متحدان" && o.c.cost <= T.farr - 1).OrderByDescending(o => o.c.range).FirstOrDefault();
                if (sup != null) { place(lead.x, t == 1 ? Math.Min(lead.y - 2.5f, 12) : Math.Max(lead.y + 2.5f, 20), out qx, out qy); Play(t, sup.i, qx, qy); return; }
            }
            if (T.farr < 6.5f && Rand() < 0.85f) return;
            var offs = opts.Where(o => (o.c.IsTroop && o.c.targets != "متحدان") || o.c.id == "atashkadeh").OrderByDescending(o => o.c.cost).ToList();
            if (offs.Count == 0) return;
            var oo = offs[(int)(Rand() * Math.Min(2, offs.Count))];
            if (oo.c.IsBuilding) { place(9, t == 1 ? 6 : 26, out qx, out qy); Play(t, oo.i, qx, qy); return; }
            place(Rand() < 0.5f ? 3.5f : 14.5f, t == 1 ? 9 : 23, out qx, out qy); Play(t, oo.i, qx, qy);
        }

        public int Phase => time < 120 ? 1 : time < 240 ? 2 : 3;   // ۱ = عادی، ۲ = فر دوبرابر، ۳ = وقت اضافه سه‌برابر

        public void Tick(float dt)
        {
            if (over) return;
            if (replay != null) while (replayIdx < replay.Count && replay[replayIdx].k <= ticks) { var r = replay[replayIdx++]; PlayInner(r.t, r.i, r.x, r.y); }
            if (replay != null && replayEnd > 0 && time >= replayEnd - 1e-3f) { over = true; winner = replayWinner; return; }   // پایان نبرد اصلی (مثلاً تسلیم)
            ticks++;
            time += dt;
            int phase = time < 120 ? 1 : time < 240 ? 2 : 3;
            foreach (var T in teams) T.farr = Math.Min(10, T.farr + dt / 2.8f * phase * elixirMul);
            for (int t = 0; t < 2; t++) if (teams[t].isAI) TickAI(t, dt);
            if (two) for (int t = 0; t < 2; t++) { var M = mates[t]; M.farr = Math.Min(10, M.farr + dt / 2.8f * phase * elixirMul); if (M.isAI) { actor = M; try { TickAI(t, dt); } finally { actor = null; } } }
            foreach (var p in pending.ToArray()) { p.t -= dt; if (p.t <= 0) { p.fn(); p.done = true; } }
            pending.RemoveAll(p => p.done);
            foreach (var z in zones) { z.t -= dt; foreach (var e in ents) if (e.alive && e.team == z.team && e.IsTroop && Hyp(e.x - z.x, e.y - z.y) <= z.r) e.buffT = 0.3f; }
            zones.RemoveAll(z => z.t <= 0);
            foreach (var L in logs)
            {
                float st = 6 * dt; L.d += st; L.y += L.dir * st;
                foreach (var e in ents.ToArray())
                    if (e.alive && e.team != L.team && e.IsTroop && !e.fly && !L.hit.Contains(e.id) && Math.Abs(e.y - L.y) < 0.8f && Math.Abs(e.x - L.x) < 1.2f + e.radius)
                    { L.hit.Add(e.id); Hurt(e, L.dmg, false); if (e.alive) { e.y = Clamp(e.y + L.dir * 2, 0.4f, H - 0.4f); e.holdT = Math.Max(e.holdT, 1.2f); } }   // گرز: پرتاب به عقب + شوک ۱٫۲ ثانیه
            }
            logs.RemoveAll(L => L.d >= 11);
            foreach (var e in ents.ToArray()) UpdEnt(e, dt);
            Separate();
            var tr = ents.Where(e => e.alive && e.IsTroop && !e.fly).ToList();
            for (int i = 0; i < tr.Count; i++) for (int j = i + 1; j < tr.Count; j++)
                {
                    Ent a = tr[i], b = tr[j]; float d = Dist(a, b), md = (a.radius + b.radius) * (a.team == b.team ? 1.3f : 0.85f);   // یاران از هم فاصله می‌گیرند؛ دشمن‌ها نزدیک‌تر می‌مانند تا در بُرد ضربه باشند (وگرنه دو نیروی درشت پشت هم گیر می‌کنند)
                    // نیروی ساختمان‌کوب (فرهاد، دیو سپید و...) نیروهای سبک‌تر را کنار می‌زند و از لایشان رد می‌شود، مثل غول در کلش
                    bool ha = a.tg == TG.Building && b.tg != TG.Building && Mass(a) > Mass(b), hb = b.tg == TG.Building && a.tg != TG.Building && Mass(b) > Mass(a);
                    if (ha || hb)
                    {
                        Ent h = ha ? a : b, o = ha ? b : a; md *= 0.8f;
                        if (d < md && d > 1e-4f)
                        {
                            float p = md - d, ux = (o.x - h.x) / d, uy = (o.y - h.y) / d, hx = 0, hy = h.team == 0 ? 1 : -1;
                            if (h.target != null) { hx = h.target.x - h.x; hy = h.target.y - h.y; float hl = Hyp(hx, hy); if (hl > 1e-3f) { hx /= hl; hy /= hl; } }
                            float px = -hy, py = hx; if (px * ux + py * uy < 0) { px = -px; py = -py; }
                            o.x = Clamp(o.x + (ux * 0.6f + px * 0.9f) * p, 0.3f, W - 0.3f); o.y = Clamp(o.y + (uy * 0.6f + py * 0.9f) * p, 0.3f, H - 0.3f);
                            h.x -= ux * p * 0.08f; h.y -= uy * p * 0.08f;
                        }
                        continue;
                    }
                    if (d < md && d > 1e-4f) { float ma = Mass(a), mb = Mass(b), p = md - d, ka = p * mb / (ma + mb), kb = p * ma / (ma + mb), ux = (a.x - b.x) / d, uy = (a.y - b.y) / d; a.x += ux * ka; a.y += uy * ka; b.x -= ux * kb; b.y -= uy * kb; }
                }
            // نیروهای پرنده هم از هم فاصله می‌گیرند
            var fl = ents.Where(e => e.alive && e.IsTroop && e.fly).ToList();
            for (int i = 0; i < fl.Count; i++) for (int j = i + 1; j < fl.Count; j++)
                {
                    Ent a = fl[i], b = fl[j]; float d = Dist(a, b), md = (a.radius + b.radius) * 1.3f;
                    if (d < md && d > 1e-4f) { float p = (md - d) / 2, ux = (a.x - b.x) / d, uy = (a.y - b.y) / d; a.x = Clamp(a.x + ux * p, 0.3f, W - 0.3f); a.y = Clamp(a.y + uy * p, 0.3f, H - 0.3f); b.x = Clamp(b.x - ux * p, 0.3f, W - 0.3f); b.y = Clamp(b.y - uy * p, 0.3f, H - 0.3f); }
                }
            // نیروی زمینی وارد بدنه‌ی برج و ساختمان نمی‌شود (کمتر از بُرد هر حمله، پس جلوی ضربه‌زدن را نمی‌گیرد)
            var solid = ents.Where(e => e.alive && (e.IsTower || e.kind == "building")).ToList();
            foreach (var a in tr) foreach (var b in solid)
                {
                    float d = Dist(a, b), md = b.radius * 0.95f + a.radius * 0.3f;
                    if (d < md) { float ux = d > 1e-4f ? (a.x - b.x) / d : (a.team == 0 ? 0 : 0), uy = d > 1e-4f ? (a.y - b.y) / d : (a.team == 0 ? 1 : -1); a.x = Clamp(b.x + ux * md, 0.3f, W - 0.3f); a.y = Clamp(b.y + uy * md, 0.3f, H - 0.3f); }
                }
            foreach (var e in tr) if (!e.jump && e.y > R0 && e.y < R1 && !OnBridge(e.x)) e.y = e.y < 16 ? R0 : R1;
            ents.RemoveAll(e => !e.alive && !e.IsTower);
            if (!over)
            {
                if (time >= 180 && crowns[0] != crowns[1]) End(crowns[0] > crowns[1] ? 0 : 1);
                else if (time >= 300) { float a = WeakestTower(0), b = WeakestTower(1); End(Math.Abs(a - b) < 1e-3f ? -1 : a > b ? 0 : 1); }
            }
        }
    }
}
