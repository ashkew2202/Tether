// Minimal JSON writer for meta.json / manifest.json / wire messages: nulls, nested objects, lists,
// invariant-culture numbers. (JsonUtility cannot write null, dictionaries or top-level lists.)
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Tether.Data
{
    /// <summary>Raw JSON text inserted as-is (already serialised).</summary>
    public readonly struct RawJson
    {
        public readonly string Text;
        public RawJson(string text) { Text = string.IsNullOrEmpty(text) ? "null" : text; }
    }

    public static class Json
    {
        public static string Write(object value, bool pretty = false)
        {
            var sb = new StringBuilder();
            Emit(sb, value, pretty ? 0 : -1);
            return sb.ToString();
        }

        static void Indent(StringBuilder sb, int level)
        {
            if (level < 0) return;
            sb.Append('\n').Append(' ', level);
        }

        static void Emit(StringBuilder sb, object v, int level)
        {
            int inner = level < 0 ? -1 : level + 1;
            switch (v)
            {
                case null: sb.Append("null"); return;
                case RawJson r: sb.Append(r.Text); return;
                case string s: Str(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case float f: Num(sb, f); return;
                case double d: Num(sb, d); return;
                case IDictionary<string, object> dict:
                {
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Indent(sb, inner);
                        Str(sb, kv.Key);
                        sb.Append(level < 0 ? ":" : ": ");
                        Emit(sb, kv.Value, inner);
                    }
                    if (!first) Indent(sb, level);
                    sb.Append('}');
                    return;
                }
                case IEnumerable list:
                {
                    sb.Append('[');
                    bool first = true;
                    foreach (var x in list)
                    {
                        if (!first) sb.Append(level < 0 ? "," : ", ");
                        first = false;
                        Emit(sb, x, inner);
                    }
                    sb.Append(']');
                    return;
                }
                default: Str(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            }
        }

        static void Num(StringBuilder sb, double d)
        {
            if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
            sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
        }

        public static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>Ordered object literal: Json.Obj(("a", 1), ("b", null)).</summary>
        public static Dictionary<string, object> Obj(params (string key, object value)[] items)
        {
            var d = new Dictionary<string, object>();
            foreach (var (k, v) in items) d[k] = v;
            return d;
        }
    }
}
