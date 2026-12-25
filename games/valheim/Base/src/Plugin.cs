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
    /// (what the game's ban, admin and permitted lists hold), whether the game
    /// counts them as admin, and on crossplay servers the PlayFab account the
    /// network connected, which their game does not get to choose.
    ///
    /// A file, not console lines: players control text the game prints to the
    /// console, and can forge a line with it (see Roster).
    ///
    /// And the owner's player actions, from their host: kick, ban, unban, make
    /// admin, remove admin (RequestBox). Requests arrive as files in
    /// BepInEx/maiServer/requests, which players cannot write; each is carried out
    /// through the game's own lists, which the game saves as its console commands
    /// would. AllowRequests switches the actions off.
    ///
    /// And trusted joins: a player the owner trusts joins without the password,
    /// from the account they were trusted on (BepInEx/maiServer/trusted.txt, see
    /// TrustGate). The only thing this mod patches (TrustPatch); if that cannot be
    /// done on this build, trust is off and nothing else changes. TrustedJoins
    /// switches it off.
    /// </summary>
    [BepInPlugin(Guid, DisplayName, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.maiserver.valheim.base";
        public const string DisplayName = "maiServer Base";
        public const string Version = "0.4.1";

        private const string ModName = "Base";
        private const string IssuesUrl = "https://github.com/maisoftapps/maiserver-game-mods/issues";
        private static readonly string[] TestedBuilds = { "l-1.0.15", "l-1.0.16", "l-1.0.32" };
        private static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(1);

        private ModLog _log = null!;
        private Guard _guard = null!;
        private LiveConfig? _live;
        private ConfigEntry<bool> _enabled = null!;
        private ConfigEntry<int> _writeEvery = null!;
        private ConfigEntry<bool> _allowRequests = null!;
        private ConfigEntry<bool> _trustedJoins = null!;
        private Roster _roster = null!;
        private StatusFile _file = null!;
        private RequestBox _box = null!;
        private TrustFile _trust = null!;
        private TrustGate? _gate;
        private bool _trustHooked;
        private bool _trustReadWarned;
        private bool _sessionBound;
        private bool _sessionWarned;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private float _nextLook;
        private bool _reporting;
        private bool _peerWarned;
        private int _requestFailures;
        private bool _requestsStopped;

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
            _allowRequests = Config.Bind("General", "AllowRequests", true,
                "On: your host's app can kick and ban players and make them admin, through files in BepInEx/maiServer/requests. Off: each request is answered as refused.");
            _trustedJoins = Config.Bind("General", "TrustedJoins", true,
                "On: players you trusted from your host's app join without the password, from the account they were trusted on. Off: everyone is asked for it.");
            _roster = new Roster(TimeSpan.FromSeconds(_writeEvery.Value));
            _file = new StatusFile(Paths.BepInExRootPath);
            _box = new RequestBox(Paths.BepInExRootPath);
            _trust = new TrustFile(Paths.BepInExRootPath);
            _gate = new TrustGate(_trust);
            // Not through the guard: a build this cannot hook costs trusted joins only.
            try
            {
                TrustPatch.Apply(_gate, Guid, _log.Info, _log.Warn);
                _trustHooked = true;
            }
            catch (Exception e)
            {
                _log.Warn($"trusted joins off: this game build cannot be hooked: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
            }
            RefreshTrust();
            // The join code is extra: a build that moved it costs only the code.
            try
            {
                GameBridge.BindSession();
                _sessionBound = true;
            }
            catch (Exception e)
            {
                _log.Warn($"join code off: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
            }

            _live = new LiveConfig(Config, _log);
            _live.Reloaded += () =>
            {
                _roster.WriteEvery = TimeSpan.FromSeconds(_writeEvery.Value);
                _log.Applied($"settings {(_enabled.Value ? "on" : "off")}, written at least every {_writeEvery.Value} s, requests {(_allowRequests.Value ? "allowed" : "refused")}, trusted joins {(_trustedJoins.Value ? "on" : "off")}");
            };

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);
            _log.Info("players: " + _file.Location);
            _log.Info("requests: " + _box.RequestsLocation + (_allowRequests.Value ? "" : " (refused: AllowRequests is off)"));
            if (_trustHooked)
                _log.Info($"trusted: {_trust.Location} ({_trust.Count} account(s))" + (_trustedJoins.Value ? "" : " (off: TrustedJoins is off)"));
            // A file left by a crash still says who was on then. Until the first
            // look, nobody is being reported. Only a warning if it fails: the looks
            // keep trying, and a disk that stays broken trips the guard there.
            try { _file.Write(_roster.Stopped(DateTime.UtcNow)); }
            catch (Exception e) { _log.Warn("could not reset the player list at startup: " + e.Message); }
        }

        private void Update()
        {
            if (_guard.Disabled || _live is null)
            {
                // The mod is off: so is trust, whatever the setting says.
                if (_gate != null) _gate.On = false;
                if (_trustHooked) TrustPatch.Check();
                return;
            }
            _guard.Try("config reload", _live.Tick);

            if (Time.unscaledTime < _nextLook) return;
            _nextLook = Time.unscaledTime + (float)LookEvery.TotalSeconds;
            RefreshTrust();
            _guard.Try("look", Look);
            // Never through the guard, whose disable is the whole mod's: see Requests.
            Requests();
        }

        private void Requests()
        {
            // Only on a running server: the game's lists and connections exist then.
            if (_requestsStopped || !GameBridge.ServerReady) return;
            try
            {
                // The list always, so untrust works with trusted joins off; trust
                // only while they work.
                _box.Process(_enabled.Value && _allowRequests.Value ? GameBridge.Actions : null, DateTime.UtcNow, _log.Info,
                    _trust, _gate is { On: true });
                _requestFailures = 0;
            }
            catch (Exception e)
            {
                // A failure carrying out one request is already that request's
                // answer. This is the folder itself failing (a full disk, say):
                // stop taking requests, and never the player list, which the guard
                // would do by switching the whole mod off.
                if (++_requestFailures == 1)
                    _log.Warn($"could not handle the requests folder, trying again: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
                if (_requestFailures < 5) return;
                _requestsStopped = true;
                _log.Warn($"requests stopped until the server restarts: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
            }
        }

        /// <summary>
        /// Trusted joins: on or off for the next join, the list re-read if it
        /// changed, and the password never left blank. Outside the guard, like
        /// requests: a list that cannot be read keeps the last one read.
        /// </summary>
        private void RefreshTrust()
        {
            if (!_trustHooked) return;
            try
            {
                TrustPatch.Check();
                _trust.Refresh();
                _trustReadWarned = false;
            }
            catch (Exception e)
            {
                if (!_trustReadWarned)
                    _log.Warn($"could not read {_trust.Location}, keeping the list read before: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
                _trustReadWarned = true;
            }
            _gate!.On = !_guard.Disabled && _enabled.Value && _trustedJoins.Value;
        }

        /// <summary>The session and join code, each look. A failure costs the code, never the list.</summary>
        private void ReadSession()
        {
            if (!_sessionBound) return;
            try
            {
                var (session, code) = GameBridge.Session();
                _roster.Session = session;
                _roster.JoinCode = code;
                _roster.SessionKnown = true;
                _sessionWarned = false;
            }
            catch (Exception e)
            {
                _roster.Session = "";
                _roster.JoinCode = "";
                _roster.SessionKnown = false;
                if (!_sessionWarned) _log.Warn($"could not read the join code: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
                _sessionWarned = true;
            }
        }

        private void OnDestroy()
        {
            // Nothing left to keep the list or the password in step: nobody skips it.
            if (_gate != null) _gate.On = false;
            if (_trustHooked)
            {
                try { TrustPatch.Check(); }
                catch (Exception e) { _log.Warn("could not check the server password: " + e.Message); }
            }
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
            }, _trust.Contains);
            if (failures > 0 && !_peerWarned)
            {
                _peerWarned = true;
                _log.Warn($"could not read {failures} player(s), left out of the list: {first!.GetType().Name}: {first.Message}");
            }
            else if (failures == 0) _peerWarned = false;

            _roster.TakingRequests = _allowRequests.Value && !_requestsStopped;
            // Whether trusted players skip the password now, requests or not: a
            // host offers Trust only when requests are taken too.
            _roster.TrustWorking = _gate is { On: true };
            ReadSession();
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
