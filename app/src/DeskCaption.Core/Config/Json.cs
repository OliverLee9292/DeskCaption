using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace DeskCaption.Config
{
    /// Small helpers over the JSON reader built into .NET Framework, so the app needs no JSON package.
    public static class Json
    {
        static JavaScriptSerializer New() => new JavaScriptSerializer { MaxJsonLength = 64 << 20, RecursionLimit = 64 };

        public static Dictionary<string, object> Object(string text)
        {
            if (New().DeserializeObject(text) is Dictionary<string, object> d)
                return d;
            throw new FormatException("expected a JSON object");
        }

        public static string Write(object o) => New().Serialize(o);

        /// Indented, for files people may open.
        public static string Pretty(object o)
        {
            var sb = new StringBuilder();
            Pretty(sb, o, 0);
            return sb.Append('\n').ToString();
        }

        static void Pretty(StringBuilder sb, object o, int depth)
        {
            string pad = new string(' ', (depth + 1) * 2),
                end = new string(' ', depth * 2);
            if (o is IDictionary<string, object> d)
            {
                if (d.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.Append("{\n")
                    .Append(
                        string.Join(
                            ",\n",
                            d.Select(kv =>
                            {
                                var s = new StringBuilder(pad + New().Serialize(kv.Key) + ": ");
                                Pretty(s, kv.Value, depth + 1);
                                return s.ToString();
                            })
                        )
                    );
                sb.Append('\n').Append(end).Append('}');
            }
            else
                sb.Append(New().Serialize(o));
        }

        public static string Str(this IDictionary<string, object> d, string key, string fallback = null) =>
            d != null && d.TryGetValue(key, out var v) && v is string s ? s : fallback;

        public static bool Bool(this IDictionary<string, object> d, string key, bool fallback = false) =>
            d != null && d.TryGetValue(key, out var v) && v is bool b ? b : fallback;

        public static double Num(this IDictionary<string, object> d, string key, double fallback = 0)
        {
            if (d == null || !d.TryGetValue(key, out var v) || v == null || v is bool)
                return fallback;
            try
            {
                return Convert.ToDouble(v, CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException)
            {
                return fallback;
            }
        }

        public static int Int(this IDictionary<string, object> d, string key, int fallback = 0) => (int)Num(d, key, fallback);

        public static Dictionary<string, object> Obj(this IDictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;

        public static object[] List(this IDictionary<string, object> d, string key) =>
            d != null && d.TryGetValue(key, out var v) && v is IEnumerable e && !(v is string) ? e.Cast<object>().ToArray() : new object[0];
    }
}
