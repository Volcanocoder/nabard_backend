// خواندن و نوشتن JSON. ‏JsonUtility خودِ Unity نه null را می‌شناسد و نه { "rakhsh": 20 } را؛ پاسخ‌های سرور هر دو را دارند.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Nabard
{
    /// <summary>One value of a JSON text. A field that is missing gives an empty value, never an exception.</summary>
    public sealed class Json : IEnumerable<Json>
    {
        static readonly Json Nothing = new Json(null);
        readonly object v;
        Json(object v) { this.v = v; }

        public bool IsNull => v == null;
        public Json this[string key] => v is Dictionary<string, Json> d && d.TryGetValue(key, out var x) ? x : Nothing;
        public Json this[int i] => v is List<Json> l && i >= 0 && i < l.Count ? l[i] : Nothing;
        public int Count => v is List<Json> l ? l.Count : v is Dictionary<string, Json> d ? d.Count : 0;
        public string Text => v as string ?? "";
        public bool Yes => v is bool b && b;
        public double Number => v is string || v == null || v is bool || v is List<Json> || v is Dictionary<string, Json> ? 0 : (double)v;
        public float Float => (float)Number;
        public int Int => (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, Number));
        public long Long => (long)Number;
        /// <summary>Milliseconds since 1970, or -1.</summary>
        public long Time => v is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeMilliseconds() : -1;
        public IEnumerable<KeyValuePair<string, Json>> Pairs => v is Dictionary<string, Json> d ? d : (IEnumerable<KeyValuePair<string, Json>>)new KeyValuePair<string, Json>[0];
        public List<string> Texts { get { var r = new List<string>(); foreach (var x in this) r.Add(x.Text); return r; } }
        public int[] Ints { get { var r = new int[Count]; for (int i = 0; i < r.Length; i++) r[i] = this[i].Int; return r; } }
        public IEnumerator<Json> GetEnumerator() => (v as List<Json> ?? new List<Json>()).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        // ---- reading
        public static Json Read(string s)
        {
            if (string.IsNullOrEmpty(s)) return Nothing;
            int i = 0;
            try { return Value(s, ref i, 0); } catch (Exception e) when (e is FormatException || e is IndexOutOfRangeException || e is OverflowException || e is ArgumentOutOfRangeException) { return Nothing; }
        }
        static void Space(string s, ref int i) { while (i < s.Length && s[i] <= ' ') i++; }
        static Json Value(string s, ref int i, int depth)
        {
            if (depth > 60) throw new FormatException();
            Space(s, ref i); char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, Json>(); i++; Space(s, ref i);
                if (s[i] == '}') { i++; return new Json(d); }
                while (true)
                {
                    Space(s, ref i); string k = Str(s, ref i); Space(s, ref i); if (s[i++] != ':') throw new FormatException();
                    d[k] = Value(s, ref i, depth + 1); Space(s, ref i); char e = s[i++]; if (e == '}') return new Json(d); if (e != ',') throw new FormatException();
                }
            }
            if (c == '[')
            {
                var l = new List<Json>(); i++; Space(s, ref i);
                if (s[i] == ']') { i++; return new Json(l); }
                while (true) { l.Add(Value(s, ref i, depth + 1)); Space(s, ref i); char e = s[i++]; if (e == ']') return new Json(l); if (e != ',') throw new FormatException(); }
            }
            if (c == '"') return new Json(Str(s, ref i));
            if (Word(s, ref i, "null")) return Nothing;
            if (Word(s, ref i, "true")) return new Json(true);
            if (Word(s, ref i, "false")) return new Json(false);
            int a = i; while (i < s.Length && "+-.eE0123456789".IndexOf(s[i]) >= 0) i++;
            return new Json(double.Parse(s.Substring(a, i - a), NumberStyles.Float, CultureInfo.InvariantCulture));
        }
        static bool Word(string s, ref int i, string w) { if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false; i += w.Length; return true; }
        static string Str(string s, ref int i)
        {
            if (s[i++] != '"') throw new FormatException(); var b = new StringBuilder();
            while (true)
            {
                char c = s[i++]; if (c == '"') return b.ToString(); if (c != '\\') { b.Append(c); continue; }
                c = s[i++];
                if (c == 'u') { b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; }
                else b.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c == 'r' ? '\r' : c == 'b' ? '\b' : c == 'f' ? '\f' : c);
            }
        }

        // ---- writing
        public static string Quote(string s)
        {
            var b = new StringBuilder("\"");
            foreach (char c in s ?? "") { if (c == '"' || c == '\\') b.Append('\\').Append(c); else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4")); else b.Append(c); }
            return b.Append('"').ToString();
        }
        public static string List(IEnumerable<string> items) { var b = new StringBuilder("["); foreach (var s in items) { if (b.Length > 1) b.Append(','); b.Append(Quote(s)); } return b.Append(']').ToString(); }
    }
}
