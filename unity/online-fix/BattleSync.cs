// آیا نبرد این گوشی با نبرد سرور یکی مانده است؟ سرور هر ۹۰ تیک اثر انگشت میدان را می‌فرستد.
using System;
using System.Collections.Generic;

namespace Nabard
{
    public class BattleSync
    {
        readonly Dictionary<int, string> expected = new Dictionary<int, string>();
        /// <summary>First tick that differed from the server, or -1.</summary>
        public int LostAt { get; private set; } = -1;

        public void Expect(int tick, string hash) { if (LostAt < 0 && !string.IsNullOrEmpty(hash)) expected[tick] = hash; }

        /// <summary>Call after every tick. True only once: the moment the two battles part ways.</summary>
        public bool Lost(Battle b, int tick)
        {
            if (LostAt >= 0 || !expected.TryGetValue(tick, out var hash)) return false;
            expected.Remove(tick);
            if (Hash(b).ToString() == hash) return false;
            LostAt = tick; expected.Clear();
            return true;
        }

        /// <summary>Same formula as BattleCore.Hash on the server.</summary>
        public static long Hash(Battle b)
        {
            unchecked
            {
                long h = 1469598103934665603L;
                foreach (var e in b.ents)
                {
                    h = (h ^ e.id) * 1099511628211L; h = (h ^ e.team) * 1099511628211L;
                    h = (h ^ Bits(e.x)) * 1099511628211L; h = (h ^ Bits(e.y)) * 1099511628211L; h = (h ^ Bits(e.hp)) * 1099511628211L;
                    h = (h ^ (e.alive ? 1 : 0)) * 1099511628211L;
                }
                for (int t = 0; t < 2; t++) h = (h ^ Bits(b.teams[t].farr)) * 1099511628211L;
                return h;
            }
        }
        static int Bits(float f) => BitConverter.SingleToInt32Bits(f);
    }
}
