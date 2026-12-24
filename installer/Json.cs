using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ZensModpack
{
    /// <summary>A JSON value that keeps key order and numbers exactly as written.</summary>
    public sealed class J
    {
        public enum K { Obj, Arr, Str, Raw }

        public K Kind;
        public string Text;                                   // Str: the value, Raw: number, true, false or null
        public List<J> Items;                                 // Arr
        public List<string> Keys;                             // Obj, in order
        public Dictionary<string, J> Map;

        public static J Obj() => new J { Kind = K.Obj, Keys = new List<string>(), Map = new Dictionary<string, J>() };
        public static J Arr(IEnumerable<J> items = null) => new J { Kind = K.Arr, Items = (items ?? new J[0]).ToList() };
        public static J S(string s) => new J { Kind = K.Str, Text = s };
        public static J N(long n) => new J { Kind = K.Raw, Text = n.ToString(CultureInfo.InvariantCulture) };
        public static J B(bool b) => new J { Kind = K.Raw, Text = b ? "true" : "false" };

        public J this[string key]
        {
            get => Kind == K.Obj && Map.TryGetValue(key, out var v) ? v : null;
            set
            {
                if (!Map.ContainsKey(key)) Keys.Add(key);
                Map[key] = value;
            }
        }

        public void Remove(string key) { if (Map.Remove(key)) Keys.Remove(key); }
        public string Str(string key, string or = "") { var v = this[key]; return v == null || v.Text == null || v.IsNull ? or : v.Text; }
        public long Num(string key, long or = 0) => long.TryParse(Str(key), NumberStyles.Any, CultureInfo.InvariantCulture, out var n) ? n : or;
        public bool Bool(string key, bool or = false) { var v = this[key]; return v == null ? or : v.Text == "true"; }
        public List<J> List(string key) => this[key]?.Items ?? new List<J>();
        public bool IsNull => Kind == K.Raw && Text == "null";
        bool IsEmpty => Kind == K.Obj && Keys.Count == 0 || Kind == K.Arr && Items.Count == 0;

        /// <summary>Same value. Lua writes an empty table as either [] or {}, and rounds numbers.</summary>
        public static bool Same(J a, J b)
        {
            if (a == null || b == null) return a == null && b == null;
            if (a.IsEmpty && b.IsEmpty) return true;
            if (a.Kind != b.Kind) return false;
            switch (a.Kind)
            {
                case K.Str: return a.Text == b.Text;
                case K.Raw:
                    if (a.Text == b.Text) return true;
                    return double.TryParse(a.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                        && double.TryParse(b.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                        && Math.Abs(x - y) <= 1e-5 * Math.Max(1, Math.Abs(x));
                case K.Arr: return a.Items.Count == b.Items.Count && a.Items.Zip(b.Items, Same).All(s => s);
                default: return a.Keys.Count == b.Keys.Count && a.Keys.All(k => b.Map.ContainsKey(k) && Same(a.Map[k], b.Map[k]));
            }
        }

        public static J Parse(string s)
        {
            int i = 0;
            if (s.Length > 0 && s[0] == '\uFEFF') i = 1;
            var v = Value(s, ref i);
            Skip(s, ref i);
            if (i < s.Length) throw Bad(i);
            return v;
        }

        static FormatException Bad(int i) => new FormatException("Not valid JSON at character " + i);
        static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static J Value(string s, ref int i)
        {
            Skip(s, ref i);
            if (i >= s.Length) throw Bad(i);
            char c = s[i];
            if (c == '"') return S(Quoted(s, ref i));
            if (c == '{')
            {
                var o = Obj();
                i++;
                Skip(s, ref i);
                while (i < s.Length && s[i] != '}')
                {
                    Skip(s, ref i);
                    if (i >= s.Length || s[i] != '"') throw Bad(i);
                    var key = Quoted(s, ref i);
                    Skip(s, ref i);
                    if (i >= s.Length || s[i++] != ':') throw Bad(i);
                    o[key] = Value(s, ref i);
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; Skip(s, ref i); }
                    else if (i >= s.Length || s[i] != '}') throw Bad(i);
                }
                if (i >= s.Length) throw Bad(i);
                i++;
                return o;
            }
            if (c == '[')
            {
                var a = Arr();
                i++;
                Skip(s, ref i);
                while (i < s.Length && s[i] != ']')
                {
                    a.Items.Add(Value(s, ref i));
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; Skip(s, ref i); }
                    else if (i >= s.Length || s[i] != ']') throw Bad(i);
                }
                if (i >= s.Length) throw Bad(i);
                i++;
                return a;
            }
            int from = i;
            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '-' || s[i] == '+' || s[i] == '.')) i++;
            if (i == from) throw Bad(i);
            return new J { Kind = K.Raw, Text = s.Substring(from, i - from) };
        }

        static string Quoted(string s, ref int i)
        {
            var b = new StringBuilder();
            i++;
            while (true)
            {
                if (i >= s.Length) throw Bad(i);
                char c = s[i++];
                if (c == '"') return b.ToString();
                if (c != '\\') { b.Append(c); continue; }
                if (i >= s.Length) throw Bad(i);
                c = s[i++];
                switch (c)
                {
                    case 'n': b.Append('\n'); break;
                    case 't': b.Append('\t'); break;
                    case 'r': b.Append('\r'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw Bad(i);
                        b.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber));
                        i += 4;
                        break;
                    default: b.Append(c); break;
                }
            }
        }

        public override string ToString() { var b = new StringBuilder(); Write(b); return b.ToString(); }

        void Write(StringBuilder b)
        {
            switch (Kind)
            {
                case K.Raw: b.Append(Text); break;
                case K.Str: WriteString(b, Text); break;
                case K.Arr:
                    b.Append('[');
                    for (int n = 0; n < Items.Count; n++) { if (n > 0) b.Append(','); Items[n].Write(b); }
                    b.Append(']');
                    break;
                default:
                    b.Append('{');
                    for (int n = 0; n < Keys.Count; n++)
                    {
                        if (n > 0) b.Append(',');
                        WriteString(b, Keys[n]);
                        b.Append(':');
                        Map[Keys[n]].Write(b);
                    }
                    b.Append('}');
                    break;
            }
        }

        static void WriteString(StringBuilder b, string s)
        {
            b.Append('"');
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') b.Append('\\').Append(c);
                else if (c == '\n') b.Append("\\n");
                else if (c == '\t') b.Append("\\t");
                else if (c == '\r') b.Append("\\r");
                else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            b.Append('"');
        }
    }

    /// <summary>Settings: the pack's change wins only where the player did not change the value.</summary>
    public static class Settings
    {
        /// <param name="before">What the pack last installed.</param>
        /// <param name="mine">What the player has now.</param>
        /// <param name="next">What the new pack version holds.</param>
        public static J Merge(J before, J mine, J next)
        {
            if (mine == null) return before != null && J.Same(before, next) ? null : next;
            if (next == null) return before != null && J.Same(before, mine) ? null : mine;
            if (mine.Kind == J.K.Obj && next.Kind == J.K.Obj)
            {
                var res = J.Obj();
                foreach (var key in mine.Keys.Concat(next.Keys.Where(k => !mine.Map.ContainsKey(k))))
                {
                    var v = Merge(before?[key], mine[key], next[key]);
                    if (v != null) res[key] = v;
                }
                return res;
            }
            return before != null && J.Same(before, mine) ? next : mine;
        }

        /// <summary>Puts every value of the pack over the player's file and keeps the rest of it.</summary>
        public static J Overlay(J mine, J next)
        {
            if (mine == null || mine.Kind != J.K.Obj || next.Kind != J.K.Obj) return next;
            var res = J.Obj();
            foreach (var key in next.Keys) res[key] = Overlay(mine[key], next[key]);
            foreach (var key in mine.Keys.Where(k => next[k] == null)) res[key] = mine[key];
            return res;
        }

        /// <summary>Ini text as sections of keys. Lines before the first section sit under "".</summary>
        public static J FromIni(string text)
        {
            var res = J.Obj();
            var at = res[""] = J.Obj();
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.StartsWith("[") && line.EndsWith("]")) at = res[line.Substring(1, line.Length - 2)] = J.Obj();
                else if (line.IndexOf('=') is var eq && eq > 0) at[line.Substring(0, eq)] = J.S(line.Substring(eq + 1));
            }
            return res;
        }

        public static string ToIni(J d)
        {
            var b = new StringBuilder();
            foreach (var section in d.Keys)
            {
                if (section != "") b.Append('[').Append(section).Append("]\r\n");
                foreach (var key in d[section].Keys) b.Append(key).Append('=').Append(d[section].Str(key)).Append("\r\n");
                if (d[section].Keys.Count > 0) b.Append("\r\n");
            }
            return b.ToString();
        }

        // SuperBLT keeps profiles and key bindings as lists. They are matched by name, not by place.
        static readonly string[][] Lists = { new[] { "profiles", "name" }, new[] { "keybinds", "id" } };

        public static J FromBlt(J d)
        {
            if (d == null) return null;
            var res = J.Obj();
            foreach (var key in d.Keys) res[key] = d[key];
            foreach (var l in Lists)
            {
                if (res[l[0]] == null) continue;
                var map = J.Obj();
                foreach (var item in d.List(l[0]))
                {
                    var key = item.Str(l[1]);
                    while (map[key] != null) key += " ";   // Two profiles can share a name.
                    map[key] = item;
                }
                res[l[0]] = map;
            }
            // The active profile is a place in the list, so it is carried by name too.
            int at = (int)d.Num("profile_index") - 1;
            var profiles = d.List("profiles");
            if (at >= 0 && at < profiles.Count) res["profile_index"] = J.S(res["profiles"].Keys[at]);
            return res;
        }

        public static J ToBlt(J d)
        {
            var res = J.Obj();
            foreach (var key in d.Keys) res[key] = d[key];
            foreach (var l in Lists)
                if (d[l[0]] != null) res[l[0]] = J.Arr(d[l[0]].Keys.Select(k => d[l[0]][k]));
            if (d["profiles"] != null)
                res["profile_index"] = J.N(Math.Max(0, d["profiles"].Keys.IndexOf(d.Str("profile_index"))) + 1);
            return res;
        }
    }
}
