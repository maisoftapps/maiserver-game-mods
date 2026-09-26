using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using MaiServer.Mods.Common;
using UnityEngine;

namespace MaiServer.Valheim.DeathRecall
{
    /// <summary>The emotes a player can use as a trigger: Valheim's own Emotes, by name. Off: none.</summary>
    public enum TriggerEmote
    {
        Off,
        Wave, Sit, Challenge, Cheer, NoNoNo, ThumbsUp, Point, BlowKiss, Bow, Cower, Cry, Despair,
        Flex, ComeHere, Headbang, Kneel, Laugh, Roar, Shrug, Dance, Relax, Toast, Rest, Vibe, LoveYou,
    }

    /// <summary>
    /// Two trips by emote: back to your tombstone, the bag of things you dropped
    /// when you died (cry, by default), and home to your spawn point (thumbs up). Server only: the server watches each player's character, and asks
    /// the player's own game to teleport them with an RPC it already understands.
    /// See GameBridge.
    ///
    /// Off until an owner switches it on (contract rule 2).
    /// </summary>
    [BepInPlugin(Guid, DisplayName, Version)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.maiserver.valheim.deathrecall";
        public const string DisplayName = "maiServer DeathRecall";
        public const string Version = "0.4.0";

        private const string ModName = "DeathRecall";
        // The public repo does not exist yet (docs/maiserver-mods.md, phase 0).
        private const string IssuesUrl = "https://maiserver.com";
        private static readonly string[] TestedBuilds = { "l-1.0.15", "l-1.0.16" };

        // A cry made while moving is cut short within a fraction of a second, and
        // clients send their character to the server every 50 ms
        // (ZDOMan.SendZDOToPeers2): look as often as there is anything new to see.
        private static readonly TimeSpan WatchEvery = TimeSpan.FromMilliseconds(50);

        private ModLog _log = null!;
        private Guard _guard = null!;
        private LiveConfig? _live;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private Recall _recall = null!;
        private object? _world;
        private WayBackFile _waysBack = null!;
        private long _worldUid;
        // Only once this world's ways back were read: a save replaces the world's
        // lines whole, and must never do so over ones it could not read.
        private bool _canSave;
        private float _nextSave;
        private bool _saveWarned;
        private float _nextWatch;

        private ConfigEntry<bool> _enabled = null!;
        private ConfigEntry<TriggerEmote> _trigger = null!;
        private ConfigEntry<TriggerEmote> _homeTrigger = null!;
        private bool _worldReady;
        private bool _firstScanLogged;
        private ConfigEntry<bool> _oncePerDeath = null!;
        private ConfigEntry<bool> _portalRules = null!;
        private ConfigEntry<int> _homeRange = null!;
        private ConfigEntry<int> _wayBackMinutes = null!;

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
            _recall = NewRecall();
            _waysBack = new WayBackFile(Paths.BepInExRootPath);

            _enabled = Config.Bind("General", "Enabled", false,
                "On: players can go back to their newest tombstone, and home to their spawn point, by emote. Off: nothing happens. " +
                "The server cannot see what a player carries, so these trips ignore the portal rule about ore and metal: " +
                "a player can carry metal out to a tombstone, or ore home.");
            _trigger = Config.Bind("General", "TriggerEmote", TriggerEmote.Cry,
                "The emote that sends a player back to their newest tombstone. Off: no trips to tombstones.");
            _homeTrigger = Config.Bind("General", "HomeEmote", TriggerEmote.ThumbsUp,
                "The emote that sends a player home to their spawn point: their bed, or the world's start if they have none. Any time. " +
                "Used again on home ground, it takes them back to where they set off from. Off: no trips home.");
            _oncePerDeath = Config.Bind("General", "OncePerDeath", false,
                "On: one trip back per tombstone. Off: as many trips as they like while it is there.");
            _homeRange = Config.Bind("General", "HomeRange", 100,
                new ConfigDescription(
                    "How far a player's home grounds reach, in metres, so that a large fort counts as home all over. " +
                    "The home emote within this of where their last trip home landed takes them back to where that trip set off from.",
                    new AcceptableValueRange<int>(25, 1000)));
            _wayBackMinutes = Config.Bind("General", "WayBackMinutes", 0,
                new ConfigDescription(
                    "How long the way back lasts after a trip home, in minutes. 0: until it is used, or replaced by another trip home, " +
                    "across logouts and server restarts. It always ends at a death or a trip to a tombstone.",
                    new AcceptableValueRange<int>(0, 10080)));
            _portalRules = Config.Bind("General", "FollowPortalRules", true,
                "On: both trips follow the world's portal rules. Blocked when portals are switched off (NoPortals), and during a boss fight when the world blocks portals then (NoBossPortals).");

            _live = new LiveConfig(Config, _log);
            // Say what is now in force, so a change made while running can be
            // checked from the console like any other applied: line.
            _live.Reloaded += () => _log.Applied("settings " + Describe());

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);

            var game = GameBridge.EmoteNames();
            var missing = Enum.GetNames(typeof(TriggerEmote)).Where(n => n != "Off" && !game.Contains(n.ToLowerInvariant())).ToList();
            if (missing.Count > 0) _log.Warn("emotes not in this build, they will never trigger: " + string.Join(", ", missing));

            _log.Info(_enabled.Value
                ? $"on ({Describe()})"
                : "off: switch Enabled on to use it");
        }

        private static string Emote(ConfigEntry<TriggerEmote> e) => e.Value == TriggerEmote.Off ? "" : e.Value.ToString().ToLowerInvariant();

        private string Describe() =>
            $"{(_enabled.Value ? "on" : "off")}, " +
            $"tombstone {(_trigger.Value == TriggerEmote.Off ? "off" : Emote(_trigger))}, " +
            $"home {(_homeTrigger.Value == TriggerEmote.Off ? "off" : Emote(_homeTrigger))}" +
            (_trigger.Value != TriggerEmote.Off && _trigger.Value == _homeTrigger.Value ? " (same emote: tombstone wins)" : "") + ", " +
            $"{(_oncePerDeath.Value ? "one trip per tombstone" : "any number of trips")}, " +
            $"portal rules {(_portalRules.Value ? "followed" : "ignored")}, " +
            $"home grounds {_homeRange.Value} m, " +
            $"way back {(_wayBackMinutes.Value == 0 ? "until used" : $"for {_wayBackMinutes.Value} min")}";

        // The wall time at the steady clock's zero, so a way back's age means the
        // same after a restart.
        private Recall NewRecall() => new Recall(DateTime.UtcNow - _clock.Elapsed);

        private void Update()
        {
            if (_guard.Disabled || _live is null) return;

            _guard.Try("config reload", _live.Tick);

            if (Time.unscaledTime < _nextWatch) return;
            _nextWatch = Time.unscaledTime + (float)WatchEvery.TotalSeconds;
            // At 50 ms a tick, 60 failures in a row is three seconds of it.
            _guard.Try("watch", Watch, failuresBeforeDisable: 60);
        }

        private void OnDestroy() => _live?.Dispose();

        private void Watch()
        {
            if (!GameBridge.ServerReady) return;

            // A player hosting can load another world without restarting the game:
            // what this mod remembered about the last one means nothing in this one.
            var world = GameBridge.CurrentWorld;
            if (!ReferenceEquals(world, _world))
            {
                // Anything still waiting to be written belongs to the world being left.
                SaveWaysBack(force: true);
                _world = world;
                _recall = NewRecall();
                _worldReady = false;
                _canSave = false;
            }

            // The prefab list exists only once a world is loaded: resolve what a
            // lookup needs on the first tick there is one, and step aside at once if
            // the game no longer has it (never a warning per player per cry).
            if (!_worldReady)
            {
                try
                {
                    if (!GameBridge.PrepareWorld()) return; // not loaded yet: next tick
                    _worldReady = true;
                    _log.Info($"world ready: {GameBridge.BedKinds} kinds of bed");
                    RestoreWaysBack();
                }
                catch (Exception e)
                {
                    _guard.Disable($"cannot find tombstones and beds in this game build: {e.GetType().Name}: {e.Message}");
                    return;
                }
            }

            // A character whose profile id has not arrived yet cannot be told apart
            // from anyone else; the next tick will have it.
            var players = GameBridge.Players().Where(p => p.Snapshot.PlayerId != 0).ToList();
            var rules = new RecallRules
            {
                Enabled = _enabled.Value,
                Trigger = Emote(_trigger),
                HomeTrigger = Emote(_homeTrigger),
                OncePerDeath = _oncePerDeath.Value,
                HomeRange = _homeRange.Value,
                BlockedBecause = _portalRules.Value ? GameBridge.PortalRuleBlocks() : null,
                WayBackFor = _wayBackMinutes.Value > 0 ? TimeSpan.FromMinutes(_wayBackMinutes.Value) : (TimeSpan?)null,
            };

            var zdoOf = new Dictionary<long, ZDO>();
            foreach (var (snapshot, zdo) in players) zdoOf[snapshot.PlayerId] = zdo;

            var actions = _recall.Tick(players.Select(p => p.Snapshot), rules, _clock.Elapsed, new WorldLookup(this));
            foreach (var action in actions)
            {
                switch (action.Kind)
                {
                    case RecallActionKind.Log:
                        _log.Info(action.Text);
                        break;
                    case RecallActionKind.Arrived:
                        _log.Applied(action.Text);
                        break;
                    case RecallActionKind.Teleport when zdoOf.TryGetValue(action.PlayerId, out var zdo):
                        GameBridge.Teleport(zdo, action.To);
                        _log.Info(action.Text);
                        break;
                    case RecallActionKind.Tell when zdoOf.TryGetValue(action.PlayerId, out var zdo):
                        GameBridge.Tell(zdo, action.Text);
                        break;
                }
            }
            SaveWaysBack();
        }

        /// <summary>
        /// The ways back kept from before a restart, for the world now loaded. A file
        /// that cannot be read costs the ways back, never the mod.
        /// </summary>
        private void RestoreWaysBack()
        {
            try
            {
                _worldUid = GameBridge.WorldUid;
                var kept = _waysBack.Load(_worldUid);
                _recall.Restore(kept);
                _canSave = true;
                _log.Info($"ways back: {kept.Count} kept from before ({_waysBack.Location})");
            }
            catch (Exception e)
            {
                // Not saved over either, until the server restarts: the file keeps them.
                _log.Warn($"could not read the ways back kept from before; this run neither uses nor saves them: {e.GetType().Name}: {e.Message}");
            }
        }

        /// <summary>
        /// Written when one is armed or cleared. A failed write is tried again every
        /// 10 s, warned about once, and never costs the trips themselves.
        /// </summary>
        private void SaveWaysBack(bool force = false)
        {
            if (!_canSave || !_recall.WayBacksChanged || (!force && Time.unscaledTime < _nextSave)) return;
            try
            {
                _waysBack.Save(_worldUid, _recall.WayBacks());
                _recall.Saved();
                _saveWarned = false;
            }
            catch (Exception e)
            {
                _nextSave = Time.unscaledTime + 10f;
                if (!_saveWarned) _log.Warn($"could not keep the ways back for after a restart, trying again: {e.GetType().Name}: {e.Message}");
                _saveWarned = true;
            }
        }

        /// <summary>
        /// One world scan per tick at most, shared by every player who asked in that
        /// tick, and none at all in a tick where nobody asked. A failure answers
        /// "nothing there" for this tick rather than losing the whole tick's
        /// decisions, and is logged.
        /// </summary>
        private sealed class WorldLookup : IWorldLookup
        {
            private static readonly IReadOnlyList<DeathSpot> NoTombstones = Array.Empty<DeathSpot>();
            private static readonly IReadOnlyList<BedSpot> NoBeds = Array.Empty<BedSpot>();
            private bool _failed;

            private readonly Plugin _plugin;
            private Dictionary<long, List<DeathSpot>>? _tombstones;
            private Dictionary<long, List<BedSpot>>? _beds;

            public WorldLookup(Plugin plugin) => _plugin = plugin;

            // Null when the lookup failed: "could not look", never "there are none".
            public IReadOnlyList<DeathSpot>? TombstonesOf(long playerId) =>
                !Scan() ? null : _tombstones!.TryGetValue(playerId, out var t) ? t : NoTombstones;

            public IReadOnlyList<BedSpot>? BedsOf(long playerId) =>
                !Scan() ? null : _beds!.TryGetValue(playerId, out var b) ? b : NoBeds;

            public Vec3? WorldStart
            {
                get
                {
                    try { return GameBridge.WorldStart(); }
                    catch (Exception e) { _plugin._log.Warn($"world start lookup failed: {e.GetType().Name}: {e.Message}"); return null; }
                }
            }

            private bool Scan()
            {
                if (_failed) return false;
                if (_tombstones != null) return true;
                try
                {
                    var clock = Stopwatch.StartNew();
                    var (tombstones, beds, looked) = GameBridge.Scan();
                    _tombstones = tombstones;
                    _beds = beds;
                    if (!_plugin._firstScanLogged)
                    {
                        _plugin._firstScanLogged = true;
                        _plugin._log.Info($"first lookup: {looked} objects in {clock.ElapsedMilliseconds} ms");
                    }
                    return true;
                }
                catch (Exception e)
                {
                    _plugin._log.Warn($"world lookup failed: {e.GetType().Name}: {e.Message}");
                    _failed = true;
                    return false;
                }
            }
        }
    }
}
