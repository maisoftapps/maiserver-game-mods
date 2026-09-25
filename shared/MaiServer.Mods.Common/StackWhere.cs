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
        private static readonly Regex Frame = new Regex(@"^\s*at\s+([^\s(]+)\s*\(");
        // A game method another mod patched runs as a generated copy:
        // "  at (wrapper dynamic-method) ZoneSystem.DMD<ZoneSystem::SendGlobalKeys>(ZoneSystem,long)".
        // Greedy up to the argument list, so a generic name keeps its own <...>.
        private static readonly Regex Patched = new Regex(@"DMD<(.+)>\(");

        /// <summary>
        /// The innermost frames, innermost first, joined with " &lt; " (read: "called
        /// from"). Empty when there is no stack to read.
        /// </summary>
        public static string Of(string? stackTrace, int frames = 3)
        {
            if (string.IsNullOrEmpty(stackTrace)) return "";
            var names = new List<string>();
            foreach (var line in stackTrace!.Split('\n'))
            {
                var patched = Patched.Match(line);
                var m = patched.Success ? null : Frame.Match(line);
                var name = patched.Success ? patched.Groups[1].Value.Replace("::", ".") : m!.Success ? m.Groups[1].Value : null;
                // Reflection's own frames say only that we called the game by reflection.
                if (name == null || name.StartsWith("System.Reflection.", System.StringComparison.Ordinal)) continue;
                names.Add(name);
                if (names.Count == frames) break;
            }
            return string.Join(" < ", names);
        }
    }
}
