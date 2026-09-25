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
    /// </code>
    /// These are for people and for health at a glance. Never let a machine DECIDE
    /// anything on a console line: players control text the game prints there (a
    /// character name, a crossplay platform id), and a line break in it prints a
    /// forged line. Anything a host acts on goes in a file only the mod writes.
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


        public void Warn(string message) => _log.LogWarning($"{_tag} {message}");
    }
}
