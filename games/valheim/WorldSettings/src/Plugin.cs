using System;
using System.Collections.Generic;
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
        public const string Version = "0.1.0";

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

        private HashSet<string> _touched = new(StringComparer.Ordinal);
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

            foreach (var spec in Settings.All)
                _entries.Add((spec, Bind(spec)));

            _live = new LiveConfig(Config, _log);
            _live.Reloaded += () => _nextApply = 0; // apply now, not on the next tick

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);

            // The table is ours; the key list is the game's. Say so if they drift.
            var known = new HashSet<string>(Settings.All.Select(s => s.Key));
            var game = GameBridge.WorldModifierKeys();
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
                _world = world;
                _touched = new HashSet<string>(StringComparer.Ordinal);
            }

            var wanted = new Dictionary<string, KeyState?>(StringComparer.Ordinal);
            foreach (var (spec, entry) in _entries)
                wanted[spec.Key] = Reconciler.Wanted(spec, entry.BoxedValue);

            var plan = Reconciler.Plan(
                Settings.All,
                wanted,
                Reconciler.ParseLines(GameBridge.WorldKeys),
                GameBridge.LiveKeys,
                _touched);

            foreach (var change in plan.Changes)
            {
                if (change.Target.Present) _bridge.Add(change.Line);
                else _bridge.Remove(change.Spec.Key);
            }
            if (plan.Changes.Count > 0) _bridge.SendToEveryone();

            // Only after every change landed: a throw above leaves _touched as it
            // was, so the next tick tries the same plan again.
            _touched = plan.Touched;
            foreach (var change in plan.Changes)
                _log.Applied(change.Describe());
        }

        private ConfigEntryBase Bind(SettingSpec spec)
        {
            if (spec.Kind == SettingKind.Flag)
                return Config.Bind(spec.Section, spec.Name, Override.WorldDefault, spec.Description);

            return Config.Bind(spec.Section, spec.Name, Settings.WorldDefault,
                new ConfigDescription(spec.Description, new AcceptableValueRange<int>(Settings.WorldDefault, spec.Max)));
        }
    }
}
