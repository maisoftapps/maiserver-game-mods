using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// BepInEx/maiServer/requests/&lt;id&gt;.req in, BepInEx/maiServer/results/&lt;id&gt;.json out.
    ///
    /// Each request runs at most once. It is claimed before it runs, by renaming
    /// it &lt;id&gt;.run (a rename is atomic); a .run found later means the server
    /// stopped or the answer could not be written mid-request, and it is answered
    /// "interrupted", never run again. A request whose result already exists is
    /// only removed. A request that does not parse may still be arriving (the
    /// host's file write is not atomic), so it is given <see cref="ArrivalGrace"/>
    /// before it is answered as invalid.
    ///
    /// A failure carrying out one request is that request's answer ("failed").
    /// Only a failure to handle the folder itself (a disk that will not take the
    /// answer) escapes, and the plugin then stops taking requests, never the
    /// player list.
    /// </summary>
    internal sealed class RequestBox
    {
        public const int MaxPerLook = 8;
        /// <summary>Files looked at per look, answered or not, so a pile of unreadable ones cannot stall the rest.</summary>
        public const int MaxLookedAt = 64;
        public static readonly TimeSpan ArrivalGrace = TimeSpan.FromSeconds(10);
        public static readonly TimeSpan KeepResults = TimeSpan.FromHours(1);

        private readonly string _requests;
        private readonly string _results;

        public RequestBox(string bepInExRoot)
        {
            var root = Path.Combine(bepInExRoot, "maiServer");
            _requests = Path.Combine(root, "requests");
            _results = Path.Combine(root, "results");
        }

        public string RequestsLocation => _requests;

        /// <summary>
        /// Handle what is waiting. <paramref name="game"/> null means requests are
        /// switched off: each is answered "off", none carried out.
        /// </summary>
        /// <returns>How many requests were answered.</returns>
        /// <param name="trust">The trusted list, or null when there is none to change.</param>
        /// <param name="trusting">Trusted joins are working (trust is refused otherwise; untrust is not).</param>
        public int Process(IServerActions? game, DateTime utcNow, Action<string>? told = null, ITrustList? trust = null, bool trusting = false)
        {
            if (!Directory.Exists(_requests)) return 0;
            Directory.CreateDirectory(_results);
            var answered = 0;

            foreach (var run in Directory.GetFiles(_requests, "*.run"))
            {
                var stem = Path.GetFileNameWithoutExtension(run);
                // Not one this box claimed; or answered already, and only the
                // request's delete was lost: never overwrite a real answer.
                if (!RequestFormat.IdPattern.IsMatch(stem) || File.Exists(ResultPath(stem)))
                {
                    File.Delete(run);
                    continue;
                }
                Answer(run, stem, Outcome.Refused("interrupted", "the server stopped while carrying this out: check the list before asking again"), utcNow);
                told?.Invoke($"request {stem} interrupted earlier; answered as such");
                answered++;
            }

            var waiting = Directory.GetFiles(_requests, "*.req")
                .Select(p => (Path: p, Written: File.GetLastWriteTimeUtc(p)))
                .OrderBy(f => f.Written).ThenBy(f => f.Path, StringComparer.Ordinal)
                .Take(MaxLookedAt);
            foreach (var (path, written) in waiting)
            {
                if (answered >= MaxPerLook) break;
                var stem = Path.GetFileNameWithoutExtension(path);
                // Not a name a host writes. It gets no answer (its result would carry
                // the same odd name, too long for the disk at worst), only removed.
                if (!RequestFormat.IdPattern.IsMatch(stem))
                {
                    File.Delete(path);
                    told?.Invoke("removed a request file with an unusable name");
                    continue;
                }
                // Already answered (a delete that failed, or a reused id): never run it twice.
                if (File.Exists(ResultPath(stem)))
                {
                    File.Delete(path);
                    continue;
                }

                string text;
                try { text = File.ReadAllText(path); }
                catch (IOException) { continue; } // still being written; next look
                catch (UnauthorizedAccessException) { continue; }

                Request request;
                try
                {
                    request = RequestFormat.Parse(text);
                    if (request.Id != stem) throw new FormatException("an id that does not match its file name");
                }
                catch (FormatException e)
                {
                    if (utcNow - written < ArrivalGrace) continue;
                    Answer(path, stem, Outcome.Refused("invalid", e.Message), utcNow);
                    told?.Invoke($"request {stem} refused: {e.Message}");
                    answered++;
                    continue;
                }

                var claimed = Path.Combine(_requests, stem + ".run");
                try { File.Move(path, claimed); }
                catch (IOException) { continue; }

                Outcome outcome;
                try
                {
                    outcome = game == null
                        ? Outcome.Refused("off", "requests are switched off in this mod's settings")
                        : RequestRunner.Run(request, game, utcNow, trust, trusting);
                }
                catch (Exception e)
                {
                    var cause = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
                    outcome = Outcome.Refused("failed", $"the game refused: {cause.GetType().Name}: {OneLine(cause.Message)}");
                }
                Answer(claimed, request.Id, outcome, utcNow);
                told?.Invoke($"request {request.Id}: {request.Kind.ToString().ToLowerInvariant()}"
                    + (request.Targets.Count > 0 ? " " + string.Join(", ", request.Targets) : "")
                    + (request.Peer != 0 ? $" (connection {request.Peer})" : "")
                    + $": {outcome.Detail}");
                answered++;
            }
            Prune(utcNow);
            return answered;
        }

        private string ResultPath(string id) => Path.Combine(_results, id + ".json");

        /// <summary>The game's messages go to the log too: one line each.</summary>
        internal static string OneLine(string s) =>
            new string(s.Take(300).Select(c => char.IsControl(c) || c == '\u2028' || c == '\u2029' ? ' ' : c).ToArray());

        private void Answer(string requestPath, string id, Outcome o, DateTime utcNow)
        {
            var json = Json.Obj(
                ("v", Json.Num(RequestFormat.Version)),
                ("id", Json.Str(id)),
                ("ok", Json.Bool(o.Ok)),
                ("code", Json.Str(o.Code)),
                ("detail", Json.Str(o.Detail)),
                ("at", Json.Str(utcNow.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))));
            var path = ResultPath(id);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, json + "\n");
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
            // Only once the answer is on disk: a request is never lost unanswered.
            File.Delete(requestPath);
        }

        private void Prune(DateTime utcNow)
        {
            foreach (var old in Directory.GetFiles(_results, "*.json").Concat(Directory.GetFiles(_results, "*.tmp")))
                if (utcNow - File.GetLastWriteTimeUtc(old) > KeepResults) File.Delete(old);
        }
    }
}
