// Unity MCP Bridge - minimal dependency-free JSON reader + writer.
// Kept ASCII-only on purpose: no BOM / encoding surprises on Windows.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace UnityMcp
{
    public enum JKind { Null, Bool, Num, Str, Arr, Obj }

    /// <summary>Minimal mutable JSON value used for tool arguments.</summary>
    public class JVal
    {
        public JKind Kind = JKind.Null;
        public bool B;
        public double N;
        public string S;
        public List<JVal> Arr;
        public Dictionary<string, JVal> Obj;

        public static JVal Null { get { return new JVal(); } }
        public static JVal Of(bool b) { return new JVal { Kind = JKind.Bool, B = b }; }
        public static JVal Of(double n) { return new JVal { Kind = JKind.Num, N = n }; }
        public static JVal Of(string s) { return s == null ? new JVal() : new JVal { Kind = JKind.Str, S = s }; }
        public static JVal NewObj() { return new JVal { Kind = JKind.Obj, Obj = new Dictionary<string, JVal>(StringComparer.OrdinalIgnoreCase) }; }
        public static JVal NewArr() { return new JVal { Kind = JKind.Arr, Arr = new List<JVal>() }; }

        public bool IsNull { get { return Kind == JKind.Null; } }

        public JVal this[string key]
        {
            get
            {
                if (Kind != JKind.Obj || Obj == null || key == null) return null;
                JVal v;
                return Obj.TryGetValue(key, out v) ? v : null;
            }
        }

        public bool Has(string key)
        {
            return Kind == JKind.Obj && Obj != null && key != null && Obj.ContainsKey(key);
        }

        public int Count { get { return Kind == JKind.Arr && Arr != null ? Arr.Count : 0; } }

        public string AsString(string fallback = null)
        {
            switch (Kind)
            {
                case JKind.Str: return S;
                case JKind.Num: return N.ToString(CultureInfo.InvariantCulture);
                case JKind.Bool: return B ? "true" : "false";
                default: return fallback;
            }
        }

        public double AsDouble(double fallback = 0)
        {
            switch (Kind)
            {
                case JKind.Num: return N;
                case JKind.Bool: return B ? 1 : 0;
                case JKind.Str:
                    double d;
                    return double.TryParse(S, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : fallback;
                default: return fallback;
            }
        }

        public int AsInt(int fallback = 0) { return (int)Math.Round(AsDouble(fallback)); }

        public bool AsBool(bool fallback = false)
        {
            switch (Kind)
            {
                case JKind.Bool: return B;
                case JKind.Num: return Math.Abs(N) > double.Epsilon;
                case JKind.Str:
                    var s = (S ?? "").Trim().ToLowerInvariant();
                    if (s == "true" || s == "1" || s == "yes" || s == "on") return true;
                    if (s == "false" || s == "0" || s == "no" || s == "off") return false;
                    return fallback;
                default: return fallback;
            }
        }

        /// <summary>Lenient accessors for tool handlers: missing keys yield defaults.</summary>
        public string Str(string key, string fallback = null) { var v = this[key]; return v == null ? fallback : v.AsString(fallback); }
        public double Num(string key, double fallback = 0) { var v = this[key]; return v == null ? fallback : v.AsDouble(fallback); }
        public int Int(string key, int fallback = 0) { var v = this[key]; return v == null ? fallback : v.AsInt(fallback); }
        public bool Bool(string key, bool fallback = false) { var v = this[key]; return v == null ? fallback : v.AsBool(fallback); }

        public static JVal Parse(string text)
        {
            if (string.IsNullOrEmpty(text)) return Null;
            int i = 0;
            return ParseValue(text, ref i);
        }

        static void SkipWs(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r')) i++;
        }

        static JVal ParseValue(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return Null;
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return Of(ParseString(s, ref i));
            if (c == 't') { i += 4; return Of(true); }
            if (c == 'f') { i += 5; return Of(false); }
            if (c == 'n') { i += 4; return Null; }
            return ParseNumber(s, ref i);
        }

        static JVal ParseObject(string s, ref int i)
        {
            var o = NewObj();
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return o; }
            while (i < s.Length)
            {
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; break; }
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                var val = ParseValue(s, ref i);
                if (key != null) o.Obj[key] = val;
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; break; }
                if (i >= s.Length) break;
                i++; // tolerate junk
            }
            return o;
        }

        static JVal ParseArray(string s, ref int i)
        {
            var a = NewArr();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return a; }
            while (i < s.Length)
            {
                a.Arr.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; break; }
                if (i >= s.Length) break;
                i++;
            }
            return a;
        }

        static string ParseString(string s, ref int i)
        {
            SkipWs(s, ref i);
            if (i >= s.Length) return null;
            if (s[i] != '"')
            {
                // bare token fallback
                int st = i;
                while (i < s.Length && s[i] != ',' && s[i] != '}' && s[i] != ']') i++;
                return s.Substring(st, i - st).Trim();
            }
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') break;
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (i + 4 <= s.Length)
                            {
                                int code;
                                if (int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                    continue;
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        static JVal ParseNumber(string s, ref int i)
        {
            int st = i;
            while (i < s.Length && ("+-0123456789.eE".IndexOf(s[i]) >= 0)) i++;
            double d;
            if (double.TryParse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                return Of(d);
            return Null;
        }

        public override string ToString() { return JsonOut.Write(this); }
    }

    /// <summary>Lenient writer: turns plain CLR objects / Unity structs into JSON text.</summary>
    public static class JsonOut
    {
        public static string Write(object value)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, int depth)
        {
            if (depth > 24) { sb.Append("null"); return; }
            if (v == null) { sb.Append("null"); return; }

            if (v is JVal) { WriteJVal(sb, (JVal)v, depth); return; }
            if (v is string) { WriteString(sb, (string)v); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is char) { WriteString(sb, v.ToString()); return; }

            if (v is float || v is double || v is decimal)
            {
                sb.Append(Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (v is int || v is long || v is short || v is byte || v is sbyte || v is uint || v is ulong || v is ushort)
            {
                sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
                return;
            }
            if (v is Enum) { WriteString(sb, v.ToString()); return; }

            if (v is Vector2) { var q = (Vector2)v; sb.Append("{\"x\":").Append(F(q.x)).Append(",\"y\":").Append(F(q.y)).Append('}'); return; }
            if (v is Vector3) { var q = (Vector3)v; sb.Append("{\"x\":").Append(F(q.x)).Append(",\"y\":").Append(F(q.y)).Append(",\"z\":").Append(F(q.z)).Append('}'); return; }
            if (v is Vector4) { var q = (Vector4)v; sb.Append("{\"x\":").Append(F(q.x)).Append(",\"y\":").Append(F(q.y)).Append(",\"z\":").Append(F(q.z)).Append(",\"w\":").Append(F(q.w)).Append('}'); return; }
            if (v is Quaternion) { var q = (Quaternion)v; sb.Append("{\"x\":").Append(F(q.x)).Append(",\"y\":").Append(F(q.y)).Append(",\"z\":").Append(F(q.z)).Append(",\"w\":").Append(F(q.w)).Append('}'); return; }
            if (v is Color) { var q = (Color)v; sb.Append("{\"r\":").Append(F(q.r)).Append(",\"g\":").Append(F(q.g)).Append(",\"b\":").Append(F(q.b)).Append(",\"a\":").Append(F(q.a)).Append('}'); return; }
            if (v is Color32) { var q = (Color32)v; sb.Append("{\"r\":").Append(q.r).Append(",\"g\":").Append(q.g).Append(",\"b\":").Append(q.b).Append(",\"a\":").Append(q.a).Append('}'); return; }
            if (v is Rect) { var q = (Rect)v; sb.Append("{\"x\":").Append(F(q.x)).Append(",\"y\":").Append(F(q.y)).Append(",\"width\":").Append(F(q.width)).Append(",\"height\":").Append(F(q.height)).Append('}'); return; }
            if (v is Bounds) { var q = (Bounds)v; sb.Append("{\"center\":"); WriteValue(sb, q.center, depth + 1); sb.Append(",\"size\":"); WriteValue(sb, q.size, depth + 1); sb.Append('}'); return; }
            if (v is UnityEngine.Object)
            {
                var o = (UnityEngine.Object)v;
                if (o == null) { sb.Append("null"); return; }
                sb.Append("{\"name\":"); WriteString(sb, o.name);
                sb.Append(",\"type\":"); WriteString(sb, o.GetType().Name);
                var asset = UnityEditor.AssetDatabase.GetAssetPath(o);
                if (!string.IsNullOrEmpty(asset)) { sb.Append(",\"assetPath\":"); WriteString(sb, asset); }
                var go = o as GameObject;
                if (go != null)
                {
                    sb.Append(",\"path\":"); WriteString(sb, UnityMcp.ObjectUtil.PathOf(go.transform));
                    sb.Append(",\"active\":").Append(go.activeInHierarchy ? "true" : "false");
                }
                var comp = o as Component;
                if (comp != null) { sb.Append(",\"gameObject\":"); WriteString(sb, UnityMcp.ObjectUtil.PathOf(comp.transform)); }
                sb.Append('}');
                return;
            }

            var dict = v as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry e in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    WriteValue(sb, e.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }

            var en = v as IEnumerable;
            if (en != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in en)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item, depth + 1);
                }
                sb.Append(']');
                return;
            }

            WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        static void WriteJVal(StringBuilder sb, JVal j, int depth)
        {
            if (j == null) { sb.Append("null"); return; }
            switch (j.Kind)
            {
                case JKind.Null: sb.Append("null"); break;
                case JKind.Bool: sb.Append(j.B ? "true" : "false"); break;
                case JKind.Num: sb.Append(j.N.ToString("R", CultureInfo.InvariantCulture)); break;
                case JKind.Str: WriteString(sb, j.S); break;
                case JKind.Arr:
                    sb.Append('[');
                    for (int i = 0; i < j.Arr.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        WriteJVal(sb, j.Arr[i], depth + 1);
                    }
                    sb.Append(']');
                    break;
                case JKind.Obj:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in j.Obj)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteString(sb, kv.Key);
                        sb.Append(':');
                        WriteJVal(sb, kv.Value, depth + 1);
                    }
                    sb.Append('}');
                    break;
            }
        }

        static string F(float f) { return f.ToString("R", CultureInfo.InvariantCulture); }

        public static void WriteString(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
