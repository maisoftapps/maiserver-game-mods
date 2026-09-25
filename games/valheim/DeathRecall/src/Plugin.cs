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
    /// <summary>The emotes a player can use as the trigger: Valheim's own Emotes, by name.</summary>
    public enum TriggerEmote
    {
        Wave, Sit, Challenge, Cheer, NoNoNo, ThumbsUp, Point, BlowKiss, Bow, Cower, Cry, Despair,
        Flex, ComeHere, Headbang, Kneel, Laugh, Roar, Shrug, Dance, Relax, Toast, Rest, Vibe, LoveYou,
    }

    /// <summary>
    /// Lets a player go back to where they last died by using an emote (cry, by
    /// default). Server only: the server watches each player's character, and asks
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
        public const string Version = "0.1.1";

        private const string ModName = "DeathRecall";
        // The public repo does not exist yet (docs/maiserver-mods.md, phase 0).
        private const string IssuesUrl = "https://maiserver.com";
        private static readonly string[] TestedBuilds = { "l-1.0.15" };

        // A cry made while moving is cut short within a fraction of a second, and
        // clients send their character to the server every 50 ms
        // (ZDOMan.SendZDOToPeers2): look as often as there is anything new to see.
        private static readonly TimeSpan WatchEvery = TimeSpan.FromMilliseconds(50);

        private ModLog _log = null!;
        private Guard _guard = null!;
        private LiveConfig? _live;
        private readonly Recall _recall = new();
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private float _nextWatch;

        private ConfigEntry<bool> _enabled = null!;
        private ConfigEntry<TriggerEmote> _trigger = null!;
        private ConfigEntry<int> _timeLimit = null!;
        private ConfigEntry<bool> _oncePerDeath = null!;
        private ConfigEntry<bool> _portalRules = null!;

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

            _enabled = Config.Bind("General", "Enabled", false,
                "On: a player can go back to where they last died by using the trigger emote. Off: nothing happens. " +
                "The server cannot see what a player carries, so this ignores the portal rule about ore and metal: " +
                "a player can use their trip back to carry metal out, or ore home.");
            _trigger = Config.Bind("General", "TriggerEmote", TriggerEmote.Cry,
                "The emote that sends a player back to where they last died.");
            _timeLimit = Config.Bind("General", "TimeLimitMinutes", 10,
                new ConfigDescription("How long after dying a player can still go back, in minutes. 0 means no limit.",
                    new AcceptableValueRange<int>(0, 1440)));
            _oncePerDeath = Config.Bind("General", "OncePerDeath", true,
                "On: one trip back per death. Off: as many trips as they like until they die again.");
            _portalRules = Config.Bind("General", "FollowPortalRules", true,
                "On: going back follows the world's portal rules. Blocked when portals are switched off (NoPortals), and during a boss fight when the world blocks portals then (NoBossPortals).");

            _live = new LiveConfig(Config, _log);

            var build = GameBridge.Build;
            _log.Ready(Version, "Valheim", build);
            if (!BuildCheck.IsTested(build, TestedBuilds))
                _log.Untested(build, IssuesUrl);

            var game = GameBridge.EmoteNames();
            var missing = Enum.GetNames(typeof(TriggerEmote)).Where(n => !game.Contains(n.ToLowerInvariant())).ToList();
            if (missing.Count > 0) _log.Warn("emotes not in this build, they will never trigger: " + string.Join(", ", missing));

            _log.Info(_enabled.Value
                ? $"on: {_trigger.Value} sends a player back to where they died"
                : "off: switch Enabled on to use it");
        }

        private void Update()
        {
            if (_guard.Disabled || _live is null) return;

            _guard.Try("config reload", _live.Tick);

            if (Time.unscaledTime < _nextWatch) return;
            _nextWatch = Time.unscaledTime + (float)WatchEvery.TotalSeconds;
            _guard.Try("watch", Watch);
        }

        private void OnDestroy() => _live?.Dispose();

        private void Watch()
        {
            if (!GameBridge.ServerReady) return;

            // A character whose profile id has not arrived yet cannot be told apart
            // from anyone else; the next tick will have it.
            var players = GameBridge.Players().Where(p => p.Snapshot.PlayerId != 0).ToList();
            var rules = new RecallRules
            {
                Enabled = _enabled.Value,
                Trigger = _trigger.Value.ToString().ToLowerInvariant(),
                TimeLimit = TimeSpan.FromMinutes(Math.Max(0, _timeLimit.Value)),
                OncePerDeath = _oncePerDeath.Value,
                BlockedBecause = _portalRules.Value ? GameBridge.PortalRuleBlocks() : null,
            };

            var zdoOf = new Dictionary<long, ZDO>();
            foreach (var (snapshot, zdo) in players) zdoOf[snapshot.PlayerId] = zdo;

            foreach (var action in _recall.Tick(players.Select(p => p.Snapshot), rules, _clock.Elapsed))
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
        }
    }
}
