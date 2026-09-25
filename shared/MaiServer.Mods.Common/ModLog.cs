using BepInEx.Logging;

namespace MaiServer.Mods.Common
{
    /// <summary>
    /// The standard log lines (docs/contract.md, rule 6). A host reads a mod's
    /// health from these without knowing anything else about it, so their shape
    /// is part of the contract: change the wording and a host stops seeing it.
    /// <code>
    /// [maiServer.WorldSettings] ready 1.0.0 on Valheim l-1.0.15
    /// [maiServer.WorldSettings] applied: nobuildcost on
    /// [maiServer.WorldSettings] untested build l-1.0.16: running, report issues at https://…
    /// [maiServer.WorldSettings] disabled: reason
    /// [maiServer.Base] event {"v":1,"type":"join",...}
    /// </code>
    /// An event line carries one JSON object, for a host to read by machine.
    /// </summary>
    internal sealed class ModLog
    {
        private readonly ManualLogSource _log;
        private readonly string _tag;

        public ModLog(ManualLogSource log, string modName)
        {
            _log = log;
            _tag = "[maiServer." + modName + "]";
        }

        public void Ready(string version, string game, string build) =>
            _log.LogInfo($"{_tag} ready {version} on {game} {build}");

        public void Applied(string what) => _log.LogInfo($"{_tag} applied: {what}");

        public void Untested(string build, string issuesUrl) =>
            _log.LogWarning($"{_tag} untested build {build}: running, report issues at {issuesUrl}");

        public void Disabled(string reason) => _log.LogError($"{_tag} disabled: {reason}");

        public void Info(string message) => _log.LogInfo($"{_tag} {message}");

        /// <summary>
        /// One structured event: a single-line JSON object, versioned by its own "v".
        /// The caller passes it encoded and on one line (Base's Json escapes every
        /// line break); a host reads one event per line.
        /// </summary>
        public void Event(string json) => _log.LogInfo($"{_tag} event {json}");

        public void Warn(string message) => _log.LogWarning($"{_tag} {message}");
    }
}
