using BepInEx;
using MaiServer.Mods.Common;

namespace MaiServer.__GameType__.__Mod__
{
    /// <summary>
    /// TODO: one sentence on what this mod does, then the contract rules it leans
    /// on hardest. Read docs/contract.md before writing anything else.
    /// </summary>
    [BepInPlugin(Guid, DisplayName, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.maiserver.__game__.__mod__";
        public const string DisplayName = "maiServer __Mod__";
        public const string Version = "0.1.0";

        private const string ModName = "__Mod__";
        private const string IssuesUrl = "https://github.com/maisoftapps/maiserver-game-mods/issues";
        private static readonly string[] TestedBuilds = { };

        private ModLog _log = null!;
        private Guard _guard = null!;
        private LiveConfig? _live;

        private void Awake()
        {
            _log = new ModLog(Logger, ModName);
            _guard = new Guard(_log);
            _guard.Startup(Initialise);
        }

        // Not named Start: Unity would call a method of that name a second time.
        private void Initialise()
        {
            // Bind settings here. Every default must leave the game as it is (contract rule 2).

            _live = new LiveConfig(Config, _log);
            _live.Reloaded += OnConfigChanged;

            var build = GameBuild();
            _log.Ready(Version, "__GameTitle__", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);
        }

        private void Update()
        {
            if (_guard.Disabled || _live is null) return;
            _guard.Try("config reload", _live.Tick);
        }

        private void OnDestroy() => _live?.Dispose();

        private void OnConfigChanged()
        {
            // Apply the new values. Runs on the game's main thread.
        }

        // TODO: the game's own version string, the one players see (Valheim:
        // Version.GetVersionString(false)). Unity's Application.version is a
        // fallback that many games never set.
        private static string GameBuild() => UnityEngine.Application.version;
    }
}
