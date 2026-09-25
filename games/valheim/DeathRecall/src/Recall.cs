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

        /// <summary>Distance on the map, ignoring height.</summary>
        public float FlatDistanceTo(Vec3 o)
        {
            var dx = X - o.X;
            var dz = Z - o.Z;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }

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
        /// <summary>Goes up by one every time the player starts or stops an emote.</summary>
        public int EmoteId { get; }
        /// <summary>The emote last started, lower-cased ("cry"), or empty once stopped.</summary>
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
        /// <summary>
        /// Set when the world's portal rules forbid a trip right now, to the reason
        /// told to the player ("Portals are switched off on this world."). Null when
        /// nothing forbids it.
        /// </summary>
        public string? BlockedBecause { get; set; }
    }

    internal enum RecallActionKind
    {
        /// <summary>Ask the player's game to teleport. Text is an info line for the log.</summary>
        Teleport,
        /// <summary>Show Text on the player's screen.</summary>
        Tell,
        /// <summary>An info line for the log.</summary>
        Log,
        /// <summary>A trip that actually happened: the log's applied: line.</summary>
        Arrived,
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

        public static RecallAction Teleport(long playerId, Vec3 to, string text) => new RecallAction(RecallActionKind.Teleport, playerId, text, to);
        public static RecallAction Tell(long playerId, string text) => new RecallAction(RecallActionKind.Tell, playerId, text, default);
        public static RecallAction Log(string text) => new RecallAction(RecallActionKind.Log, 0, text, default);
        public static RecallAction Arrived(string text) => new RecallAction(RecallActionKind.Arrived, 0, text, default);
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
    ///
    /// A trip only counts once the player is seen to arrive. The player's own game
    /// can refuse a teleport without saying so (Player.TeleportTo: for two seconds
    /// after spawning or using a portal), and a refused trip must not use up the
    /// player's one trip back.
    /// </summary>
    internal sealed class Recall
    {
        /// <summary>Close enough to the target, on the map, to call it arrived.</summary>
        public const float ArrivedWithin = 10f;
        /// <summary>A distant teleport waits for the area to load: at least 8 s, often more.</summary>
        public static readonly TimeSpan ArriveTimeout = TimeSpan.FromSeconds(30);

        private sealed class State
        {
            public string Body = "";
            public bool WasDead;
            public int EmoteBaseline;
            public bool HasDeath;
            public Vec3 DeathAt;
            public TimeSpan DiedAt;
            public bool Used;
            public bool Pending;
            public TimeSpan SentAt;
        }

        private readonly Dictionary<long, State> _players = new Dictionary<long, State>();

        public List<RecallAction> Tick(IEnumerable<PlayerSnapshot> players, RecallRules rules, TimeSpan now)
        {
            var actions = new List<RecallAction>();
            foreach (var p in players)
            {
                if (!_players.TryGetValue(p.PlayerId, out var st))
                {
                    // First sight: take the emote counter and the dead flag as they
                    // stand, so nothing that happened before this mod was watching
                    // triggers anything.
                    _players[p.PlayerId] = new State { Body = p.Body, EmoteBaseline = p.EmoteId, WasDead = p.Dead };
                    continue;
                }

                if (st.Body != p.Body)
                {
                    // A new body (a respawn, or a reconnect). Its emote counter starts
                    // afresh. A trip in flight did not arrive in the old body.
                    st.Body = p.Body;
                    st.EmoteBaseline = p.EmoteId;
                    st.WasDead = false;
                    if (st.Pending) GiveBack(p, st, actions);
                }

                if (p.Dead)
                {
                    if (!st.WasDead)
                    {
                        st.HasDeath = true;
                        st.DiedAt = now;
                        st.Used = false;
                        st.Pending = false;
                        actions.Add(RecallAction.Log($"{p.Name} died at {p.Position}"));
                    }
                    // Keep following the body until it is gone: it falls, or slides
                    // down a slope, and settles where the tombstone is. The first dead
                    // tick can be mid-air, and the teleport puts a player at exactly
                    // the height it is given.
                    st.DeathAt = p.Position;
                }
                st.WasDead = p.Dead;

                if (st.Pending && !p.Dead)
                {
                    if (p.Position.FlatDistanceTo(st.DeathAt) <= ArrivedWithin)
                    {
                        st.Pending = false;
                        st.Used = true;
                        actions.Add(RecallAction.Arrived($"{p.Name} is back at {st.DeathAt}"));
                    }
                    else if (now - st.SentAt > ArriveTimeout)
                    {
                        GiveBack(p, st, actions);
                    }
                }

                if (p.EmoteId == st.EmoteBaseline) continue;
                st.EmoteBaseline = p.EmoteId;

                if (!rules.Enabled || p.Dead || st.Pending) continue;
                if (!string.Equals(p.Emote, rules.Trigger, StringComparison.OrdinalIgnoreCase)) continue;

                actions.AddRange(Decide(p, st, rules, now));
            }
            return actions;
        }

        private static void GiveBack(PlayerSnapshot p, State st, List<RecallAction> actions)
        {
            st.Pending = false;
            actions.Add(RecallAction.Tell(p.PlayerId, "That did not work. Try again in a moment."));
            actions.Add(RecallAction.Log($"{p.Name} did not arrive; the trip back is still theirs"));
        }

        private static IEnumerable<RecallAction> Decide(PlayerSnapshot p, State st, RecallRules rules, TimeSpan now)
        {
            // No death yet: say nothing. Plenty of players use the trigger emote
            // just to use it.
            if (!st.HasDeath) yield break;

            if (rules.OncePerDeath && st.Used)
            {
                yield return RecallAction.Tell(p.PlayerId, "You have already gone back since you last died.");
                yield break;
            }
            if (rules.TimeLimit > TimeSpan.Zero && now - st.DiedAt > rules.TimeLimit)
            {
                var minutes = rules.TimeLimit.TotalMinutes;
                yield return RecallAction.Tell(p.PlayerId,
                    $"Too late: it has been more than {minutes:0} minute{(minutes == 1 ? "" : "s")} since you died.");
                yield break;
            }
            if (rules.BlockedBecause != null)
            {
                yield return RecallAction.Tell(p.PlayerId, rules.BlockedBecause);
                yield break;
            }

            st.Pending = true;
            st.SentAt = now;
            yield return RecallAction.Teleport(p.PlayerId, st.DeathAt, $"sending {p.Name} back to {st.DeathAt}");
            yield return RecallAction.Tell(p.PlayerId, "Taking you back to where you died.");
        }
    }
}
