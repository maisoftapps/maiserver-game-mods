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

        public float DistanceTo(Vec3 o)
        {
            var dx = X - o.X;
            var dy = Y - o.Y;
            var dz = Z - o.Z;
            return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public Vec3 Up(float by) => new Vec3(X, Y + by, Z);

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

    /// <summary>
    /// A place a player died, with the world time it happened (ZNet.GetTime ticks,
    /// the clock a tombstone stamps into s_timeOfDeath).
    /// </summary>
    internal sealed class DeathSpot
    {
        public DeathSpot(Vec3 position, long worldTicks)
        {
            Position = position;
            WorldTicks = worldTicks;
        }

        public Vec3 Position { get; }
        public long WorldTicks { get; }
    }

    internal sealed class RecallRules
    {
        public bool Enabled { get; set; }
        /// <summary>Lower-cased emote name, as the game sends it.</summary>
        public string Trigger { get; set; } = "cry";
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
    /// The place to go back to is the player's newest tombstone, and nothing else;
    /// see Decide. Deaths are also watched as they happen, whether or not the
    /// feature is enabled (it changes nothing by itself), to explain a missing
    /// tombstone. That is kept per player id,
    /// so it survives a reconnect, but not a server restart.
    ///
    /// A trip only counts once the player is seen to arrive. The player's own game
    /// can refuse a teleport without saying so (Player.TeleportTo: for two seconds
    /// after spawning or using a portal), and a refused trip must not use up the
    /// player's one trip back.
    /// </summary>
    internal sealed class Recall
    {
        /// <summary>Close enough to the target to call it arrived.</summary>
        public const float ArrivedWithin = 10f;
        /// <summary>
        /// Player.UpdateTeleport pins the player to the target once its timer passes
        /// 2 s, before the area has loaded, so the server sees them there about 2 s
        /// after a teleport starts. Nothing by 10 s means the game refused it.
        /// </summary>
        public static readonly TimeSpan ArriveTimeout = TimeSpan.FromSeconds(10);
        /// <summary>
        /// Land a little above the tombstone, as a portal lands a player above its
        /// target: a tombstone that settled into a slope would otherwise put the
        /// player's feet under the surface.
        /// </summary>
        public const float LandAbove = 0.5f;

        private sealed class State
        {
            public string Body = "";
            public bool WasDead;
            public int EmoteBaseline;
            // Whether this mod has seen the player die, to explain a missing tombstone.
            public bool HasDeath;
            // The tombstone a trip was last used for, by its time of death.
            public bool HasUsed;
            public long UsedTicks;
            // A trip on its way.
            public bool Pending;
            public TimeSpan SentAt;
            public Vec3 Target;
            public long TargetTicks;
        }

        private readonly Dictionary<long, State> _players = new Dictionary<long, State>();

        /// <param name="now">A steady clock, for the arrival timeout.</param>
        /// <param name="newestTombstone">
        /// The player's newest tombstone, or null. Only called when a player uses the
        /// trigger emote, because finding it means looking through the world.
        /// </param>
        public List<RecallAction> Tick(IEnumerable<PlayerSnapshot> players, RecallRules rules, TimeSpan now,
            Func<long, DeathSpot?> newestTombstone)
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
                    // afresh. A trip in flight did not arrive in the old body. A body
                    // first seen already dead still counts as a death, quietly.
                    st.Body = p.Body;
                    st.EmoteBaseline = p.EmoteId;
                    st.WasDead = p.Dead;
                    if (p.Dead) st.HasDeath = true;
                    if (st.Pending) GiveBack(p, st, actions);
                }

                if (p.Dead)
                {
                    if (!st.WasDead)
                    {
                        st.HasDeath = true;
                        st.Pending = false;
                        actions.Add(RecallAction.Log($"{p.Name} died at {p.Position}"));
                    }
                }
                st.WasDead = p.Dead;

                if (st.Pending && !p.Dead)
                {
                    if (p.Position.DistanceTo(st.Target) <= ArrivedWithin)
                    {
                        st.Pending = false;
                        st.HasUsed = true;
                        st.UsedTicks = st.TargetTicks;
                        actions.Add(RecallAction.Arrived($"{p.Name} is back at {st.Target}"));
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

                actions.AddRange(Decide(p, st, rules, now, newestTombstone(p.PlayerId)));
            }
            return actions;
        }

        private static void GiveBack(PlayerSnapshot p, State st, List<RecallAction> actions)
        {
            st.Pending = false;
            actions.Add(RecallAction.Tell(p.PlayerId, "That did not work. Try again in a moment."));
            actions.Add(RecallAction.Log($"{p.Name} did not arrive; the trip back is still theirs"));
        }

        private static IEnumerable<RecallAction> Decide(PlayerSnapshot p, State st, RecallRules rules, TimeSpan now,
            DeathSpot? tomb)
        {
            // Strictly the player's newest tombstone: the point is getting back to
            // their things. It is in the world, so it survives a restart and covers
            // deaths from before this mod was running, and it has come to rest, so
            // the teleport (which lands at exactly the height it is given) puts them
            // on the ground. The game removes a tombstone once it is emptied.
            var death = tomb;
            if (death == null)
            {
                // Plenty of players use the trigger emote just to use it: only speak
                // up when there was a death to be confused about.
                if (st.HasDeath)
                    yield return RecallAction.Tell(p.PlayerId, "No tombstone to go back to: it has been emptied, or nothing was dropped.");
                yield break;
            }

            // No time limit, deliberately: a tombstone from before this mod was running
            // only carries game time, which sleeping fast-forwards, so a limit would
            // mean different things for different deaths. One trip per tombstone, and
            // the game removing an emptied one, already bound it.
            if (rules.OncePerDeath && st.HasUsed && st.UsedTicks == death.WorldTicks)
            {
                yield return RecallAction.Tell(p.PlayerId, "You have already gone back since you last died.");
                yield break;
            }
            if (rules.BlockedBecause != null)
            {
                yield return RecallAction.Tell(p.PlayerId, rules.BlockedBecause);
                yield break;
            }

            st.Pending = true;
            st.SentAt = now;
            st.Target = death.Position.Up(LandAbove);
            st.TargetTicks = death.WorldTicks;
            yield return RecallAction.Teleport(p.PlayerId, st.Target, $"sending {p.Name} back to {death.Position}");
            yield return RecallAction.Tell(p.PlayerId, "Taking you back to where you died.");
        }
    }
}
