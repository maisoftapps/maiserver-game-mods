using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// Just enough JSON to write the status file. The mod builds against the game's
    /// own framework with no packages, so there is no serializer to lean on, and
    /// a player name can hold any character at all.
    /// </summary>
    internal static class Json
    {
        public static string Str(string? s)
        {
            if (s == null) return "null";
            var b = new StringBuilder(s.Length + 2).Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        // Control characters, and the line separators some readers treat
                        // as newlines, so the file stays one clean line per value.
                        // DEL and the C1 range too: some line readers split on U+0085.
                        if (c < 0x20 || (c >= 0x7f && c <= 0x9f) || c == '\u2028' || c == '\u2029')
                            b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else b.Append(c);
                        break;
                }
            }
            return b.Append('"').ToString();
        }

        public static string Num(long n) => n.ToString(CultureInfo.InvariantCulture);

        public static string Bool(bool v) => v ? "true" : "false";

        /// <summary>An object from already-encoded values, keys in the order given.</summary>
        public static string Obj(params (string Key, string Value)[] fields)
        {
            var b = new StringBuilder("{");
            for (var i = 0; i < fields.Length; i++)
            {
                if (i > 0) b.Append(',');
                b.Append(Str(fields[i].Key)).Append(':').Append(fields[i].Value);
            }
            return b.Append('}').ToString();
        }

        public static string Arr(IEnumerable<string> items) => "[" + string.Join(",", items) + "]";
    }
}
