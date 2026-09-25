using System;
using System.Diagnostics;
using BepInEx;
using BepInEx.Configuration;
using MaiServer.Mods.Common;
using UnityEngine;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// Who is on the server, written to the console as structured event lines a
    /// host can read by machine: joins, leaves, and the full player list. Each
    /// player comes with their name, their platform id (what the game's ban,
    /// admin and permitted lists hold), and on crossplay servers the PlayFab
    /// account the network connected, which their game does not get to choose.
    ///
    /// It changes nothing in the game (contract rule 2 holds trivially), patches
    /// nothing, and only reads the server's own list of connections.
    /// </summary>
    [BepInPlugin(Guid, DisplayName, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.maiserver.valheim.base";
        public const string DisplayName = "maiServer Base";
        public const string Version = "0.1.0";

        private const string ModName = "Base";
        private const string IssuesUrl = "https://maiserver.com";
        private static readonly string[] TestedBuilds = { "l-1.0.15" };
        private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

        private ModLog _log = null!;
        private Guard _guard = null!;
        private LiveConfig? _live;
        private ConfigEntry<bool> _enabled = null!;
        private ConfigEntry<int> _listEvery = null!;
        private Roster _roster = null!;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private float _nextLook;

        private void Awake()
        {
            _log = new ModLog(Logger, ModName);
            _guard = new Guard(_log);
            _guard.Startup(Initialise);
        }

        // Not named Start: Unity would call a method of that name a second time.
        private void Initialise()
        {
            _enabled = Config.Bind("General", "Enabled", true,
                "On: joins, leaves and the player list are written to the server console as event lines. It changes nothing in the game.");
            _listEvery = Config.Bind("General", "ListEverySeconds", 60,
                new ConfigDescription(
                    "The full player list is written whenever it changes, and at least this often, so a reader that missed the start still learns who is on.",
                    new AcceptableValueRange<int>(10, 3600)));
            _roster = new Roster(TimeSpan.FromSeconds(_listEvery.Value));

            _live = new LiveConfig(Config, _log);
            _live.Reloaded += () =>
            {
                _roster.ListEvery = TimeSpan.FromSeconds(_listEvery.Value);
                _log.Applied($"settings {(_enabled.Value ? "on" : "off")}, list every {_listEvery.Value} s");
            };

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);
        }

        private void Update()
        {
            if (_guard.Disabled || _live is null) return;
            _guard.Try("config reload", _live.Tick);

            if (Time.unscaledTime < _nextLook) return;
            _nextLook = Time.unscaledTime + (float)LookEvery.TotalSeconds;
            _guard.Try("look", Look);
        }

        private void OnDestroy() => _live?.Dispose();

        private void Look()
        {
            if (!_enabled.Value || !GameBridge.ServerReady) return;
            foreach (var e in _roster.Update(GameBridge.Players(), _clock.Elapsed, DateTime.UtcNow))
                _log.Event(e);
        }
    }
}
