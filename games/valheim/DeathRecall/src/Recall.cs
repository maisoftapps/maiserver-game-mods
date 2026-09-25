using System;
using System.Collections.Generic;
using System.Globalization;

namespace MaiServer.Valheim.DeathRecall
{
    /// <summary>A position, without Unity, so the logic below tests on plain .NET.</summary>
    internal readonly struct Vec3
    {
        public Vec3(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public float X { get; }
        public float Y { get; }
        public float Z { get; }

        /// <summary>Map coordinates, as players read them: x and z. y is height.</summary>
        public override string ToString() =>
            string.Format(CultureInfo.InvariantCulture, "{0:0}, {1:0}", X, Z);
    }

    /// <summary>What the server can see of one player's character, read fresh each tick.</summary>
    internal sealed class PlayerSnapshot
    {
        public PlayerSnapshot(long playerId, string name, string body, bool dead, int emoteId, string emote, Vec3 position)
        {
            PlayerId = playerId;
            Name = name;
            Body = body;
            Dead = dead;
            EmoteId = emoteId;
            Emote = emote;
            Position = position;
        }

        /// <summary>The player's profile id: the same across deaths and reconnects.</summary>
        public long PlayerId { get; }
        public string Name { get; }
        /// <summary>Identifies this body. A new body after a respawn has a new one.</summary>
        public string Body { get; }
        public bool Dead { get; }
        /// <summary>Goes up by one every time the player starts an emote.</summary>
        public int EmoteId { get; }
        /// <summary>The emote in progress, lower-cased ("cry"), or empty.</summary>
        public string Emote { get; }
        public Vec3 Position { get; }
    }

    internal sealed class RecallRules
    {
        public bool Enabled { get; set; }
        /// <summary>Lower-cased emote name, as the game sends it.</summary>
        public string Trigger { get; set; } = "cry";
        /// <summary>Zero means no limit.</summary>
        public TimeSpan TimeLimit { get; set; } = TimeSpan.FromMinutes(10);
        public bool OncePerDeath { get; set; } = true;
        /// <summary>True while the world blocks portals during a boss fight and one is on.</summary>
        public bool BossFightBlocks { get; set; }
    }

    internal enum RecallActionKind
    {
        Teleport,
        Tell,
        Log,
    }

    internal sealed class RecallAction
    {
        private RecallAction(RecallActionKind kind, long playerId, string text, Vec3 to)
        {
            Kind = kind;
            PlayerId = playerId;
            Text = text;
            To = to;
        }

        public RecallActionKind Kind { get; }
        public long PlayerId { get; }
        public string Text { get; }
        public Vec3 To { get; }

        /// <summary>Text is the log line for it: "sent Name back to x, z".</summary>
        public static RecallAction Teleport(long playerId, Vec3 to, string text) => new RecallAction(RecallActionKind.Teleport, playerId, text, to);
        public static RecallAction Tell(long playerId, string text) => new RecallAction(RecallActionKind.Tell, playerId, text, default);
        public static RecallAction Log(string text) => new RecallAction(RecallActionKind.Log, 0, text, default);
    }

    /// <summary>
    /// Watches every player's character and decides when to send one back to where
    /// they died. Pure: the Plugin reads snapshots from the game and carries out
    /// the actions, so every rule here is tested without the game.
    ///
    /// Deaths are tracked whether or not the feature is enabled (it changes nothing
    /// by itself), so switching it on mid-session works for a death that already
    /// happened. State is kept per player id, so it survives a reconnect, but not a
    /// server restart.
    /// </summary>
    internal sealed class Recall
    {
        private sealed class State
        {
            public string Body = "";
            public bool WasDead;
            public int EmoteBaseline;
            public bool HasDeath;
            public Vec3 DeathAt;
            public TimeSpan DiedAt;
            public bool Used;
        }

        private readonly Dictionary<long, State> _players = new Dictionary<long, State>();

        public List<RecallAction> Tick(IEnumerable<PlayerSnapshot> players, RecallRules rules, TimeSpan now)
        {
            var actions = new List<RecallAction>();
            foreach (var p in players)
            {
                if (!_players.TryGetValue(p.PlayerId, out var st))
                {
                    st = new State { Body = p.Body, EmoteBaseline = p.EmoteId, WasDead = p.Dead };
                    _players[p.PlayerId] = st;
                    // First sight: take the emote counter as it stands, so an emote
                    // made before this mod was watching never triggers anything.
                    continue;
                }

                if (st.Body != p.Body)
                {
                    // A new body (a respawn, or a reconnect). Its emote counter starts
                    // afresh, and it is not dead yet.
                    st.Body = p.Body;
                    st.EmoteBaseline = p.EmoteId;
                    st.WasDead = p.Dead;
                    continue;
                }

                if (p.Dead && !st.WasDead)
                {
                    st.HasDeath = true;
                    st.DeathAt = p.Position;
                    st.DiedAt = now;
                    st.Used = false;
                    actions.Add(RecallAction.Log($"{p.Name} died at {p.Position}"));
                }
                st.WasDead = p.Dead;

                if (p.EmoteId == st.EmoteBaseline) continue;
                st.EmoteBaseline = p.EmoteId;

                if (!rules.Enabled || p.Dead) continue;
                if (!string.Equals(p.Emote, rules.Trigger, StringComparison.OrdinalIgnoreCase)) continue;

                actions.AddRange(Decide(p, st, rules, now));
            }
            return actions;
        }

        private static IEnumerable<RecallAction> Decide(PlayerSnapshot p, State st, RecallRules rules, TimeSpan now)
        {
            if (!st.HasDeath)
            {
                yield return RecallAction.Tell(p.PlayerId, "No death to go back to yet.");
                yield break;
            }
            if (rules.OncePerDeath && st.Used)
            {
                yield return RecallAction.Tell(p.PlayerId, "You have already gone back since you last died.");
                yield break;
            }
            if (rules.TimeLimit > TimeSpan.Zero && now - st.DiedAt > rules.TimeLimit)
            {
                yield return RecallAction.Tell(p.PlayerId,
                    $"Too late: it has been more than {rules.TimeLimit.TotalMinutes:0} minutes since you died.");
                yield break;
            }
            if (rules.BossFightBlocks)
            {
                yield return RecallAction.Tell(p.PlayerId, "Not while a boss fight is on.");
                yield break;
            }

            st.Used = true;
            yield return RecallAction.Teleport(p.PlayerId, st.DeathAt, $"sent {p.Name} back to {st.DeathAt}");
            yield return RecallAction.Tell(p.PlayerId, "Taking you back to where you died.");
        }
    }
}
