using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using MaiServer.Mods.Common;
using UnityEngine;

namespace MaiServer.Valheim.WorldSettings
{
    /// <summary>
    /// Every Valheim world modifier as a live, server-only setting.
    ///
    /// Each setting starts at WorldDefault, which leaves the world's own modifier
    /// alone, so installing this changes nothing. Set one and it applies to
    /// everyone within a second or two, with no restart and no rejoin: the server
    /// changes the key and pushes the key set to every player, which vanilla
    /// clients already accept. See GameBridge for why the world file is never
    /// written.
    /// </summary>
    [BepInPlugin(Guid, DisplayName, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.maiserver.valheim.worldsettings";
        public const string DisplayName = "maiServer WorldSettings";
        public const string Version = "0.1.2";

        private const string ModName = "WorldSettings";
        // The public repo does not exist yet (docs/maiserver-mods.md, phase 0).
        private const string IssuesUrl = "https://maiserver.com";
        private static readonly string[] TestedBuilds = { "l-1.0.15" };

        private static readonly TimeSpan ApplyEvery = TimeSpan.FromSeconds(1);

        private ModLog _log = null!;
        private Guard _guard = null!;
        private GameBridge _bridge = null!;
        private LiveConfig? _live;
        private readonly List<(SettingSpec Spec, ConfigEntryBase Entry)> _entries = new();
        private List<SettingSpec> _present = new();
        private readonly ChurnGuard _churn = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        private HashSet<string> _touched = new(StringComparer.Ordinal);
        // The server's key set changed and the players have not been sent it yet.
        // A send that fails is owed until one succeeds: the change itself has
        // already landed, so the next plan is empty, and without this nothing
        // would ever send it (BTX 2, 2026-09-25: a failed send left a player on
        // free building after it had been switched off).
        private bool _sendOwed;
        private object? _world;
        private float _nextApply;

        private void Awake()
        {
            _log = new ModLog(Logger, ModName);
            _guard = new Guard(_log);
            _guard.Startup(Initialise);
        }

        // Not named Start: Unity would call a method of that name a second time.
        private void Initialise()
        {
            _bridge = GameBridge.Bind();

            // Only what this game build has: see Settings.Present for why a
            // removed key must never be applied.
            var game = GameBridge.WorldModifierKeys();
            _present = Settings.Present(game);
            foreach (var spec in _present)
                _entries.Add((spec, Bind(spec)));

            _live = new LiveConfig(Config, _log);
            _live.Reloaded += () => _nextApply = 0; // apply now, not on the next tick

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);

            // The table is ours; the key list is the game's. Say so if they drift.
            var known = new HashSet<string>(Settings.All.Select(s => s.Key));
            var unmanaged = game.Where(k => !known.Contains(k)).ToList();
            var gone = known.Where(k => !game.Contains(k)).ToList();
            if (unmanaged.Count > 0) _log.Info("not managed, new in this build? " + string.Join(", ", unmanaged));
            if (gone.Count > 0) _log.Warn("not in this build, ignored: " + string.Join(", ", gone));

            var overrides = _entries.Where(e => Reconciler.Wanted(e.Spec, e.Entry.BoxedValue) is not null)
                .Select(e => e.Spec.Name + "=" + e.Entry.BoxedValue).ToList();
            _log.Info(overrides.Count == 0
                ? "no overrides: every setting keeps the world's own value"
                : "overrides: " + string.Join(", ", overrides));
        }

        private void Update()
        {
            if (_guard.Disabled || _live is null) return;

            _guard.Try("config reload", _live.Tick);

            if (Time.unscaledTime < _nextApply) return;
            _nextApply = Time.unscaledTime + (float)ApplyEvery.TotalSeconds;
            _guard.Try("apply", Apply);
            // At one a second, thirty in a row is half a minute of players out of
            // step with the server, which is when it should stop and say so.
            if (_sendOwed) _guard.Try("send the settings to players", SendOwed, failuresBeforeDisable: 30);
        }

        private void OnDestroy() => _live?.Dispose();

        private void Apply()
        {
            if (!GameBridge.ServerReady) return;

            // A player hosting can load a different world without restarting the
            // game. Keys this mod held in the last world mean nothing in this one.
            var world = GameBridge.CurrentWorld;
            if (!ReferenceEquals(world, _world))
            {
                _touched = new HashSet<string>(StringComparer.Ordinal);
                _sendOwed = false;
                if (_bridge.ServerHandlesKeyBroadcast())
                {
                    _guard.Disable("this game build handles the key broadcast on the server, so applying would rewrite the world file");
                    return;
                }
                // Only once the check has passed: were it to throw, the world must
                // not count as checked, or the next tick would apply unchecked.
                _world = world;
            }

            var wanted = new Dictionary<string, KeyState?>(StringComparer.Ordinal);
            foreach (var (spec, entry) in _entries)
                wanted[spec.Key] = Reconciler.Wanted(spec, entry.BoxedValue);

            var now = _clock.Elapsed;
            var active = _present.Where(s => !_churn.IsPaused(s.Key, now)).ToList();
            var plan = Reconciler.Plan(
                active,
                wanted,
                Reconciler.ParseLines(GameBridge.WorldKeys),
                GameBridge.LiveKeys,
                _touched);

            var applied = 0;
            try
            {
                foreach (var change in plan.Changes)
                {
                    if (change.Target.Present) _bridge.Add(change.Line);
                    else _bridge.Remove(change.Spec.Key);
                    applied++;
                    _log.Applied(change.Describe());
                    if (_churn.Record(change.Spec.Key, change.ChurnToken, now))
                        _log.Warn($"something else keeps changing {change.Spec.Key}; leaving it alone for {ChurnGuard.Pause.TotalMinutes:0} minutes");
                }
            }
            finally
            {
                // Whatever reached the server's key set is owed to the players, even
                // when a later change threw. Sent as its own step (SendOwed), so a
                // failing send neither hides this exception nor stops enforcement.
                if (applied > 0) _sendOwed = true;
            }

            // Only after every change landed: a throw above leaves _touched as it
            // was, so the next tick tries the same plan again. Paused keys keep
            // whatever hold they had.
            var touched = plan.Touched;
            foreach (var key in _touched)
                if (_churn.IsPaused(key, now)) touched.Add(key);
            _touched = touched;
        }

        private void SendOwed()
        {
            if (!GameBridge.ServerReady) return;
            _bridge.SendToEveryone();
            _sendOwed = false;
        }

        private ConfigEntryBase Bind(SettingSpec spec)
        {
            if (spec.Kind == SettingKind.Flag)
                return Config.Bind(spec.Section, spec.Name, Override.WorldDefault, spec.Description);

            // BepInEx ranges are one interval, so -1 (WorldDefault) and 0..Min-1
            // are both inside it; Reconciler.Wanted raises the latter to Min.
            return Config.Bind(spec.Section, spec.Name, Settings.WorldDefault,
                new ConfigDescription(spec.Description, new AcceptableValueRange<int>(Settings.WorldDefault, spec.Max)));
        }
    }
}
