using System;
using System.Diagnostics;
using BepInEx;
using BepInEx.Configuration;
using MaiServer.Mods.Common;
using UnityEngine;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// Who is on the server, in a status file a host reads by machine
    /// (BepInEx/maiServer/status.json): each player's name, their platform id
    /// (what the game's ban, admin and permitted lists hold), and on crossplay
    /// servers the PlayFab account the network connected, which their game does
    /// not get to choose.
    ///
    /// A file, not console lines: players control text the game prints to the
    /// console, and can forge a line with it (see Roster). It changes nothing in
    /// the game (contract rule 2 holds trivially), patches nothing, and only reads
    /// the server's own list of connections.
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
        private ConfigEntry<int> _writeEvery = null!;
        private Roster _roster = null!;
        private StatusFile _file = null!;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private float _nextLook;
        private bool _reporting;
        private bool _peerWarned;

        private void Awake()
        {
            _log = new ModLog(Logger, ModName);
            _guard = new Guard(_log);
            _guard.Startup(Initialise);
        }

        // Not named Start: Unity would call a method of that name a second time.
        private void Initialise()
        {
            GameBridge.Bind();

            _enabled = Config.Bind("General", "Enabled", true,
                "On: who is on the server is kept in BepInEx/maiServer/status.json, for your host or tools to read. It changes nothing in the game.");
            _writeEvery = Config.Bind("General", "WriteEverySeconds", 60,
                new ConfigDescription(
                    "The file is rewritten whenever the list changes, and at least this often, so its time stamp also says the server is up.",
                    new AcceptableValueRange<int>(10, 3600)));
            _roster = new Roster(TimeSpan.FromSeconds(_writeEvery.Value));
            _file = new StatusFile(Paths.BepInExRootPath);

            _live = new LiveConfig(Config, _log);
            _live.Reloaded += () =>
            {
                _roster.WriteEvery = TimeSpan.FromSeconds(_writeEvery.Value);
                _log.Applied($"settings {(_enabled.Value ? "on" : "off")}, written at least every {_writeEvery.Value} s");
            };

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);
            _log.Info("players: " + _file.Location);
            // A file left by a crash still says who was on then. Until the first
            // look, nobody is being reported. Only a warning if it fails: the looks
            // keep trying, and a disk that stays broken trips the guard there.
            try { _file.Write(_roster.Stopped(DateTime.UtcNow)); }
            catch (Exception e) { _log.Warn("could not reset the player list at startup: " + e.Message); }
        }

        private void Update()
        {
            if (_guard.Disabled || _live is null) return;
            _guard.Try("config reload", _live.Tick);

            if (Time.unscaledTime < _nextLook) return;
            _nextLook = Time.unscaledTime + (float)LookEvery.TotalSeconds;
            _guard.Try("look", Look);
        }

        private void OnDestroy()
        {
            _live?.Dispose();
            // The server is shutting down: say so, rather than leave a list that
            // looks current until its time stamp goes stale.
            if (_reporting)
            {
                try { _file.Write(_roster.Stopped(DateTime.UtcNow)); }
                catch (Exception e) { _log.Warn("could not mark the player list stopped: " + e.Message); }
            }
        }

        private void Look()
        {
            if (!_enabled.Value)
            {
                if (!_reporting) return;
                _file.Write(_roster.Stopped(DateTime.UtcNow));
                _roster.Reset();
                _reporting = false;
                return;
            }
            if (!GameBridge.ServerReady)
            {
                // A player host went back to the menu, or the server is going down.
                if (!_reporting) return;
                _file.Write(_roster.Stopped(DateTime.UtcNow));
                _roster.Reset();
                _reporting = false;
                return;
            }

            var failures = 0;
            Exception? first = null;
            var players = GameBridge.Players(e =>
            {
                failures++;
                first ??= e;
            });
            if (failures > 0 && !_peerWarned)
            {
                _peerWarned = true;
                _log.Warn($"could not read {failures} player(s), left out of the list: {first!.GetType().Name}: {first.Message}");
            }
            else if (failures == 0) _peerWarned = false;

            var contents = _roster.Update(players, _clock.Elapsed, DateTime.UtcNow, failures);
            if (contents == null) return;
            _file.Write(contents);
            // Only now: a write that threw is due again next look, and a disk that
            // keeps failing trips the guard instead of going quiet.
            _roster.Written();
            _reporting = true;
        }
    }
}
