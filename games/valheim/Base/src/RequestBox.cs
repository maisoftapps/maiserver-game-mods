using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// BepInEx/maiServer/requests/&lt;id&gt;.req in, BepInEx/maiServer/results/&lt;id&gt;.json out.
    ///
    /// Each request runs at most once: its result is written before the request is
    /// deleted, and a request whose result already exists is only deleted. A
    /// request that does not parse may still be arriving (the host's file write is
    /// not atomic), so it is given <see cref="ArrivalGrace"/> before it is
    /// answered as invalid.
    /// </summary>
    internal sealed class RequestBox
    {
        public const int MaxPerLook = 8;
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
        /// Handle what is waiting. <paramref name="game"/> null means the owner
        /// switched requests off: each is answered, none carried out.
        /// </summary>
        /// <returns>How many requests were answered.</returns>
        public int Process(IServerActions? game, DateTime utcNow, Action<string>? told = null)
        {
            if (!Directory.Exists(_requests)) return 0;
            Directory.CreateDirectory(_results);
            var answered = 0;
            foreach (var path in Directory.GetFiles(_requests, "*.req").OrderBy(p => p, StringComparer.Ordinal).Take(MaxPerLook))
            {
                var stem = Path.GetFileNameWithoutExtension(path);
                var resultPath = Path.Combine(_results, stem + ".json");
                // Already answered (a delete that failed last time): never run it twice.
                if (File.Exists(resultPath))
                {
                    File.Delete(path);
                    continue;
                }

                string text;
                try { text = File.ReadAllText(path); }
                catch (IOException) { continue; } // still being written; next look

                Request request;
                try
                {
                    request = RequestFormat.Parse(text);
                    if (request.Id != stem) throw new FormatException("an id that does not match its file name");
                }
                catch (FormatException e)
                {
                    if (utcNow - File.GetLastWriteTimeUtc(path) < ArrivalGrace) continue;
                    Answer(path, resultPath, stem, Outcome.Refused("invalid", e.Message), utcNow);
                    told?.Invoke($"request {Safe(stem)} refused: {e.Message}");
                    answered++;
                    continue;
                }

                var outcome = game == null
                    ? Outcome.Refused("off", "requests are switched off in this mod's settings")
                    : RequestRunner.Run(request, game, utcNow);
                Answer(path, resultPath, request.Id, outcome, utcNow);
                told?.Invoke($"request {request.Id} ({request.Kind.ToString().ToLowerInvariant()}): {outcome.Detail}");
                answered++;
            }
            Prune(utcNow);
            return answered;
        }

        private static void Answer(string requestPath, string resultPath, string id, Outcome o, DateTime utcNow)
        {
            var json = Json.Obj(
                ("v", Json.Num(RequestFormat.Version)),
                ("id", Json.Str(id)),
                ("ok", Json.Bool(o.Ok)),
                ("code", Json.Str(o.Code)),
                ("detail", Json.Str(o.Detail)),
                ("at", Json.Str(utcNow.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))));
            var tmp = resultPath + ".tmp";
            File.WriteAllText(tmp, json + "\n");
            if (File.Exists(resultPath)) File.Replace(tmp, resultPath, null);
            else File.Move(tmp, resultPath);
            // Only once the answer is on disk: a request is never lost unanswered.
            File.Delete(requestPath);
        }

        private void Prune(DateTime utcNow)
        {
            foreach (var old in Directory.GetFiles(_results, "*.json"))
                if (utcNow - File.GetLastWriteTimeUtc(old) > KeepResults) File.Delete(old);
        }

        // A file name the host did not choose could hold anything; the log gets a tame version.
        private static string Safe(string s) => new string(s.Take(64).Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '?').ToArray());
    }
}
