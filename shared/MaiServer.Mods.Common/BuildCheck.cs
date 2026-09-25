using System;
using System.Collections.Generic;

namespace MaiServer.Mods.Common
{
    /// <summary>
    /// Contract rule 3, second half: know whether this game build is one the mod
    /// was tested on. An untested build is not refused (most game updates break
    /// nothing), it is announced, so a host can tell "running on a build nobody
    /// has checked" from "running on a build we checked".
    /// </summary>
    internal static class BuildCheck
    {
        public static bool IsTested(string build, IEnumerable<string> testedBuilds)
        {
            foreach (var tested in testedBuilds)
                if (string.Equals(tested, build, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}
