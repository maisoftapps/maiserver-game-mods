using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MaiServer.Valheim.DeathRecall
{
    /// <summary>
    /// Each player's way back, kept across a server restart:
    /// BepInEx/maiServer/deathrecall-waysback.txt. One line per player per world,
    /// space-separated, all numbers:
    ///
    ///   &lt;world uid&gt; &lt;player id&gt; &lt;to x y z&gt; &lt;landed x y z&gt; &lt;armed, UTC ticks&gt;
    ///
    /// "//" lines are comments. Lines for other worlds are kept as they are, so a
    /// server that switches worlds and back finds its ways back again. A line that
    /// does not read is skipped, never fatal: the worst it costs is one way back.
    /// </summary>
    internal sealed class WayBackFile
    {
        private const string Header =
            "// maiServer DeathRecall: where each player's thumbs up takes them back to. Written by the mod.\n" +
            "// world uid, player id, back to (x y z), home landed (x y z), when (UTC ticks)\n";

        private readonly string _path;

        public WayBackFile(string bepInExRoot) => _path = Path.Combine(Path.Combine(bepInExRoot, "maiServer"), "deathrecall-waysback.txt");

        public string Location => _path;

        /// <summary>This world's ways back. None when there is no file.</summary>
        public List<WayBack> Load(long worldUid)
        {
            var list = new List<WayBack>();
            if (!File.Exists(_path)) return list;
            foreach (var line in File.ReadAllLines(_path))
                if (Parse(line, out var world, out var w) && world == worldUid) list.Add(w!);
            return list;
        }

        /// <summary>Replace this world's ways back with these; other worlds' lines stay.</summary>
        public void Save(long worldUid, IEnumerable<WayBack> now)
        {
            var kept = File.Exists(_path)
                ? File.ReadAllLines(_path).Where(l => !l.StartsWith("//", StringComparison.Ordinal) && l.Trim().Length > 0
                    && !(Parse(l, out var world, out _) && world == worldUid)).ToList()
                : new List<string>();
            var text = Header + string.Concat(kept.Select(l => l + "\n"))
                + string.Concat(now.OrderBy(w => w.PlayerId).Select(w => Line(worldUid, w) + "\n"));
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            // On disk before the rename, so a power cut never leaves an empty file.
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                var bytes = new System.Text.UTF8Encoding(false).GetBytes(text);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(_path)) File.Replace(tmp, _path, null);
            else File.Move(tmp, _path);
        }

        // G9 round-trips every float on every runtime ("R" has not always, on Mono).
        private static string N(float f) => f.ToString("G9", CultureInfo.InvariantCulture);

        internal static string Line(long worldUid, WayBack w) => string.Join(" ",
            worldUid.ToString(CultureInfo.InvariantCulture), w.PlayerId.ToString(CultureInfo.InvariantCulture),
            N(w.To.X), N(w.To.Y), N(w.To.Z), N(w.Landed.X), N(w.Landed.Y), N(w.Landed.Z),
            w.ArmedUtc.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture));

        internal static bool Parse(string line, out long worldUid, out WayBack? w)
        {
            worldUid = 0;
            w = null;
            if (line.StartsWith("//", StringComparison.Ordinal)) return false;
            var f = line.Trim().Split(' ');
            if (f.Length != 9) return false;
            const NumberStyles Num = NumberStyles.Float;
            var c = CultureInfo.InvariantCulture;
            var xs = new float[6];
            if (!long.TryParse(f[0], NumberStyles.AllowLeadingSign, c, out worldUid)) return false;
            if (!long.TryParse(f[1], NumberStyles.AllowLeadingSign, c, out var player) || player == 0) return false;
            for (var i = 0; i < 6; i++)
                if (!float.TryParse(f[2 + i], Num, c, out xs[i]) || float.IsNaN(xs[i]) || float.IsInfinity(xs[i])) return false;
            if (!long.TryParse(f[8], NumberStyles.None, c, out var ticks) || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks) return false;
            w = new WayBack(player, new Vec3(xs[0], xs[1], xs[2]), new Vec3(xs[3], xs[4], xs[5]), new DateTime(ticks, DateTimeKind.Utc));
            return true;
        }
    }
}
