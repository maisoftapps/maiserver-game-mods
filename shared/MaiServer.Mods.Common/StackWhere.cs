using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace MaiServer.Mods.Common
{
    /// <summary>
    /// Where an exception happened, as a few method names on one line, so a
    /// warning in a server log can be diagnosed without a debugger. A message
    /// alone ("Object reference not set to an instance of an object") says
    /// nothing about which of a dozen game calls failed.
    /// </summary>
    internal static class StackWhere
    {
        // Mono and .NET both write "  at Type.Method (args) ..." or "  at Type.Method(args) ...".
        private static readonly Regex Frame = new Regex(@"^\s*at\s+([^\s(]+)\s*\(", RegexOptions.Multiline);

        /// <summary>
        /// The innermost frames, innermost first, joined with " &lt; " (read: "called
        /// from"). Empty when there is no stack to read.
        /// </summary>
        public static string Of(string? stackTrace, int frames = 3)
        {
            if (string.IsNullOrEmpty(stackTrace)) return "";
            var names = new List<string>();
            foreach (Match m in Frame.Matches(stackTrace))
            {
                // Reflection's own frames say only that we called the game by reflection.
                var name = m.Groups[1].Value;
                if (name.StartsWith("System.Reflection.", System.StringComparison.Ordinal)) continue;
                names.Add(name);
                if (names.Count == frames) break;
            }
            return string.Join(" < ", names);
        }
    }
}
