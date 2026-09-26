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

    /// <summary>A tombstone: which one, where, and when its owner died (world time ticks).</summary>
    internal sealed class DeathSpot
    {
        public DeathSpot(string id, Vec3 position, long worldTicks)
        {
            Id = id;
            Position = position;
            WorldTicks = worldTicks;
        }

        public string Id { get; }
        public Vec3 Position { get; }
        public long WorldTicks { get; }
    }

    /// <summary>A bed a player has claimed. Position is where the game respawns them: beside it, on the floor.</summary>
    internal sealed class BedSpot
    {
        public BedSpot(string id, Vec3 position)
        {
            Id = id;
            Position = position;
        }

        public string Id { get; }
        public Vec3 Position { get; }
    }

    /// <summary>
    /// What the world holds, looked up only when it matters: finding tombstones and
    /// beds means looking through every object in the world. Null means the lookup
    /// failed, which is not the same as "none".
    /// </summary>
    internal interface IWorldLookup
    {
        IReadOnlyList<DeathSpot>? TombstonesOf(long playerId);
        IReadOnlyList<BedSpot>? BedsOf(long playerId);
        /// <summary>Where new players start: the sacrificial stones. Null if the world has none.</summary>
        Vec3? WorldStart { get; }
    }

    internal sealed class RecallRules
    {
        public bool Enabled { get; set; }
        /// <summary>Emote to go back to the newest tombstone, lower-cased as the game sends it. Empty: off.</summary>
        public string Trigger { get; set; } = "cry";
        /// <summary>Emote to go home, to the player's spawn point. Empty: off.</summary>
        public string HomeTrigger { get; set; } = "thumbsup";
        /// <summary>One trip per tombstone. Off by default: any number while it is there.</summary>
        public bool OncePerDeath { get; set; }
        /// <summary>
        /// How far a player's home grounds reach. Anywhere within this of where the
        /// trip home put them counts as home, so a large fort is all home, and the
        /// home emote there brings them back to where they set off from.
        /// </summary>
        public float HomeRange { get; set; } = 100f;
        /// <summary>
        /// Set when the world's portal rules forbid a trip right now, to the reason
        /// told to the player. Null when nothing forbids it.
        /// </summary>
        public string? BlockedBecause { get; set; }
        /// <summary>
        /// How long a way back lasts after the trip home. Null: until it is used, or
        /// replaced (Darryl, 2026-09-26: keep it, across logouts and restarts).
        /// </summary>
        public TimeSpan? WayBackFor { get; set; }
    }

    /// <summary>One player's way back, as kept across a restart (see WayBackFile).</summary>
    internal sealed class WayBack
    {
        public WayBack(long playerId, Vec3 to, Vec3 landed, DateTime armedUtc)
        {
            PlayerId = playerId;
            To = to;
            Landed = landed;
            ArmedUtc = armedUtc;
        }

        public long PlayerId { get; }
        /// <summary>Where the trip home set off from: where the way back goes.</summary>
        public Vec3 To { get; }
        /// <summary>Where the trip home put them: home ground is measured from here.</summary>
        public Vec3 Landed { get; }
        public DateTime ArmedUtc { get; }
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
    /// Watches every player's character and decides when to send one somewhere:
    /// back to their newest tombstone (the cry, by default), or home to their
    /// spawn point (thumbs up, by default). Pure: the Plugin reads snapshots from
    /// the game and carries out the actions, so every rule here is tested without
    /// the game.
    ///
    /// A trip only counts once the player is seen to arrive. The player's own game
    /// can refuse a teleport without saying so (Player.TeleportTo: for two seconds
    /// after spawning or using a portal).
    ///
    /// What it remembers (deaths seen, tombstones visited, where players respawn,
    /// which beds they had) is kept per player id, so it survives a reconnect, but
    /// not a server restart. Except each player's way back: the Plugin keeps
    /// those in a file (<see cref="WayBacks"/>, <see cref="Restore"/>).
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
        /// Land a little above the target, as a portal does, so a spot that settled
        /// into a slope never puts the player's feet under the surface.
        /// </summary>
        public const float LandAbove = 0.5f;
        /// <summary>Game.FindSpawnPoint puts a player at the world's start this far above its marker.</summary>
        public const float LandAboveStart = 2f;
        /// <summary>A respawn within this of a bed's spawn spot was at that bed.</summary>
        public const float AtBedWithin = 3f;
        /// <summary>
        /// A lookup walks every object in the world. A player spamming the emote
        /// gets one every few seconds, not twenty a second.
        /// </summary>
        public static readonly TimeSpan LookupCooldown = TimeSpan.FromSeconds(3);

        private enum TripKind
        {
            Tombstone,
            Home,
            /// <summary>The way back: home again, to wherever the trip home set off from.</summary>
            Back,
        }

        private sealed class State
        {
            // False for a player known only from a restored way back: their first
            // sight still takes the baselines below.
            public bool Seen;
            public string Body = "";
            public bool WasDead;
            public int EmoteBaseline;
            // Whether this mod has seen the player die, to explain a missing tombstone.
            public bool HasDeath;
            // Tombstones a trip was used for, when OncePerDeath is on.
            public readonly HashSet<string> Used = new HashSet<string>(StringComparer.Ordinal);
            // Where the game last respawned them after a death: exactly their spawn point
            // then, and the bed it was at, if any ("" for none).
            public bool HasRespawn;
            public Vec3 RespawnAt;
            public TimeSpan RespawnSeen;
            public string RespawnBed = "";
            // Beds this player owned the last time we looked, and when each first appeared
            // (null: already there the first time we looked, so when is unknown). Looked
            // at when they join, when they respawn, and on a trip home, so a bed that
            // appears later really was claimed later.
            public bool BedsKnown;
            public readonly Dictionary<string, TimeSpan?> BedSeen = new Dictionary<string, TimeSpan?>(StringComparer.Ordinal);
            // Throttle for the world lookup, per trip kind.
            public TimeSpan? LastTombLookup;
            public TimeSpan? LastHomeLookup;
            // Where the last trip home set off from, once the player got there, and
            // where that trip put them. The home emote within HomeRange of the
            // latter is the way back to the former.
            public bool HasWayBack;
            public Vec3 WayBackTo;
            public Vec3 HomeLanded;
            public TimeSpan WayBackAt;
            // A trip on its way.
            public bool Pending;
            public TripKind PendingKind;
            public TimeSpan SentAt;
            public Vec3 Target;
            public string TargetId = "";
            // Where a trip home set off from, to become the way back if it arrives.
            public Vec3 HomeSetOffFrom;
        }

        private readonly Dictionary<long, State> _players = new Dictionary<long, State>();
        // Wall time at the steady clock's zero, so a way back's age survives a restart.
        private readonly DateTime _epoch;

        /// <param name="epochUtc">Wall time (UTC) when the steady clock passed to Tick read zero.</param>
        public Recall(DateTime? epochUtc = null) =>
            _epoch = epochUtc ?? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>A way back was armed or cleared since the last <see cref="Saved"/>.</summary>
        public bool WayBacksChanged { get; private set; }

        /// <summary>Every player's way back now, for the file.</summary>
        public List<WayBack> WayBacks()
        {
            var list = new List<WayBack>();
            foreach (var kv in _players)
                if (kv.Value.HasWayBack)
                    list.Add(new WayBack(kv.Key, kv.Value.WayBackTo, kv.Value.HomeLanded, _epoch + kv.Value.WayBackAt));
            return list;
        }

        /// <summary>What <see cref="WayBacks"/> returned is on disk.</summary>
        public void Saved() => WayBacksChanged = false;

        /// <summary>The ways back kept from before a restart. Call before the first Tick.</summary>
        public void Restore(IEnumerable<WayBack> kept)
        {
            foreach (var w in kept)
            {
                if (!_players.TryGetValue(w.PlayerId, out var st)) _players[w.PlayerId] = st = new State();
                st.HasWayBack = true;
                st.WayBackTo = w.To;
                st.HomeLanded = w.Landed;
                st.WayBackAt = w.ArmedUtc - _epoch;
            }
        }

        private void ClearWayBack(State st)
        {
            if (!st.HasWayBack) return;
            st.HasWayBack = false;
            WayBacksChanged = true;
        }

        /// <param name="now">A steady clock.</param>
        /// <param name="world">Consulted only when a player asks for a trip.</param>
        public List<RecallAction> Tick(IEnumerable<PlayerSnapshot> players, RecallRules rules, TimeSpan now, IWorldLookup world)
        {
            var actions = new List<RecallAction>();
            // Past a limit, a way back is gone for good, online or not: lifting the
            // limit later must not bring it back.
            if (rules.WayBackFor is TimeSpan limit)
                foreach (var st in _players.Values)
                    if (st.HasWayBack && now - st.WayBackAt > limit) ClearWayBack(st);
            foreach (var p in players)
            {
                var tracksHome = rules.Enabled && rules.HomeTrigger.Length > 0;
                if (!_players.TryGetValue(p.PlayerId, out var st) || !st.Seen)
                {
                    // First sight: take the emote counter and the dead flag as they
                    // stand, so nothing from before this mod was watching triggers,
                    // and the beds they own now as the baseline for "claimed since".
                    // A way back restored from before a restart is kept.
                    if (st == null) _players[p.PlayerId] = st = new State();
                    st.Seen = true;
                    st.Body = p.Body;
                    st.EmoteBaseline = p.EmoteId;
                    st.WasDead = p.Dead;
                    // Dead already: a way back kept from before is somewhere they have
                    // since left behind, as with any death.
                    if (p.Dead) Died(st);
                    if (tracksHome) Baseline(st, world.BedsOf(p.PlayerId), null);
                    continue;
                }

                if (st.Body != p.Body)
                {
                    // A new body. After a death it is a respawn, and the game has put
                    // it exactly at the player's spawn point: the one place the server
                    // can learn it (it lives in the player's own profile). Otherwise
                    // it is a reconnect, at wherever they logged out.
                    if (st.WasDead && !p.Dead)
                    {
                        st.HasRespawn = true;
                        st.RespawnAt = p.Position;
                        st.RespawnSeen = now;
                        st.RespawnBed = "";
                        // Every bed they own now was claimed before this respawn, so none
                        // of them can outrank it; and which one they respawned at, if any.
                        if (tracksHome)
                        {
                            var beds = world.BedsOf(p.PlayerId);
                            Baseline(st, beds, now);
                            foreach (var b in beds ?? (IReadOnlyList<BedSpot>)Array.Empty<BedSpot>())
                                if (b.Position.DistanceTo(p.Position) <= AtBedWithin) st.RespawnBed = b.Id;
                        }
                    }
                    st.Body = p.Body;
                    st.EmoteBaseline = p.EmoteId;
                    st.WasDead = p.Dead;
                    if (p.Dead) Died(st);
                    if (st.Pending) GiveBack(p, st, actions);
                }

                if (p.Dead && !st.WasDead)
                {
                    Died(st);
                    st.Pending = false;
                    actions.Add(RecallAction.Log($"{p.Name} died at {p.Position}"));
                }
                st.WasDead = p.Dead;

                if (st.Pending && !p.Dead)
                {
                    if (p.Position.DistanceTo(st.Target) <= ArrivedWithin)
                    {
                        st.Pending = false;
                        if (st.PendingKind == TripKind.Tombstone)
                        {
                            st.Used.Add(st.TargetId);
                            // The tombstone is where they are now: a way back from
                            // before it is somewhere they have since left behind.
                            ClearWayBack(st);
                            actions.Add(RecallAction.Arrived($"{p.Name} is back at their tombstone, {st.Target}"));
                        }
                        else if (st.PendingKind == TripKind.Home)
                        {
                            // Only now that they are really home is there a way back:
                            // a trip the game refused leaves them where they were.
                            // From anywhere a trip home can start, a hop across their
                            // own base included (Darryl, 2026-09-25: a tombstone 67 m
                            // out, inside the fort, still wants the toggle). A trip
                            // only starts beyond ArrivedWithin of home (GoHome says
                            // "already home" nearer), so it set off from somewhere else.
                            st.HasWayBack = true;
                            st.WayBackTo = st.HomeSetOffFrom;
                            st.HomeLanded = st.Target;
                            st.WayBackAt = now;
                            WayBacksChanged = true;
                            actions.Add(RecallAction.Arrived($"{p.Name} is home, {st.Target}"));
                        }
                        else
                        {
                            ClearWayBack(st);
                            actions.Add(RecallAction.Arrived($"{p.Name} is back where they were, {st.Target}"));
                        }
                    }
                    else if (now - st.SentAt > ArriveTimeout)
                    {
                        GiveBack(p, st, actions);
                    }
                }

                if (p.EmoteId == st.EmoteBaseline) continue;
                st.EmoteBaseline = p.EmoteId;

                if (!rules.Enabled || p.Dead || st.Pending) continue;
                var toTombstone = Is(p.Emote, rules.Trigger);
                var toHome = !toTombstone && Is(p.Emote, rules.HomeTrigger);
                if (!toTombstone && !toHome) continue;

                // Cheap refusals first: nothing below may cost a world lookup.
                if (rules.BlockedBecause != null)
                {
                    actions.Add(RecallAction.Tell(p.PlayerId, rules.BlockedBecause));
                    continue;
                }
                // The way back is a place already known: no world lookup, no cooldown.
                // Only from home: on home ground, and nearer home than the spot it
                // goes to, so standing at (or near) that spot the emote means home,
                // never a trip onto their own feet. And, if the owner set a limit, only
                // while it is fresh.
                if (toHome && st.HasWayBack && rules.WayBackFor is TimeSpan lasts && now - st.WayBackAt > lasts) ClearWayBack(st);
                if (toHome && st.HasWayBack
                    && p.Position.DistanceTo(st.HomeLanded) <= rules.HomeRange
                    && p.Position.DistanceTo(st.HomeLanded) < p.Position.DistanceTo(st.WayBackTo))
                {
                    actions.AddRange(Send(p, st, now, TripKind.Back, st.WayBackTo.Up(LandAbove), "",
                        "Taking you back to where you were.", $"sending {p.Name} back to where they were, {st.WayBackTo}"));
                    continue;
                }

                var last = toTombstone ? st.LastTombLookup : st.LastHomeLookup;
                if (last.HasValue && now - last.Value < LookupCooldown) continue;
                if (toTombstone) st.LastTombLookup = now;
                else st.LastHomeLookup = now;

                actions.AddRange(toTombstone ? ToTombstone(p, st, rules, now, world) : Home(p, st, rules, now, world));
            }
            return actions;
        }

        private const string TryAgain = "Could not look that up just now. Try again in a moment.";

        /// <summary>
        /// Said on the way home. Every trip home leaves a way back (GoHome sends
        /// none from beside home), and that is the half nobody expects.
        /// </summary>
        public static string HomeTell(TimeSpan? wayBackFor) => wayBackFor is TimeSpan lasts
            ? $"Taking you home. Use the same emote here within {Lasting(lasts)} to go back."
            : "Taking you home. Use the same emote here to go back.";

        private static string Lasting(TimeSpan t) =>
            t.TotalMinutes < 120 ? $"{(int)t.TotalMinutes} minute{((int)t.TotalMinutes == 1 ? "" : "s")}"
            : t.TotalHours < 48 ? $"{(int)t.TotalHours} hours"
            : $"{(int)t.TotalDays} days";

        /// <summary>
        /// A death: the cry is the trip that matters now, and a way back from before
        /// it is somewhere they have since left behind.
        /// </summary>
        private void Died(State st)
        {
            st.HasDeath = true;
            ClearWayBack(st);
        }

        /// <summary>
        /// Brings the bed record up to date. Beds not seen before are stamped `seenAt`
        /// (null: when unknown). A failed lookup changes nothing.
        /// </summary>
        private static void Baseline(State st, IReadOnlyList<BedSpot>? beds, TimeSpan? seenAt)
        {
            if (beds == null) return;
            var present = new HashSet<string>(StringComparer.Ordinal);
            foreach (var b in beds)
            {
                present.Add(b.Id);
                if (!st.BedSeen.ContainsKey(b.Id)) st.BedSeen[b.Id] = st.BedsKnown ? seenAt : null;
            }
            foreach (var gone in new List<string>(st.BedSeen.Keys))
                if (!present.Contains(gone)) st.BedSeen.Remove(gone);
            st.BedsKnown = true;
        }

        private static bool Is(string emote, string trigger) =>
            trigger.Length > 0 && string.Equals(emote, trigger, StringComparison.OrdinalIgnoreCase);

        private static void GiveBack(PlayerSnapshot p, State st, List<RecallAction> actions)
        {
            st.Pending = false;
            actions.Add(RecallAction.Tell(p.PlayerId, "That did not work. Try again in a moment."));
            actions.Add(RecallAction.Log($"{p.Name} did not arrive; the trip is still theirs"));
        }

        private static RecallAction[] Send(PlayerSnapshot p, State st, TimeSpan now, TripKind kind, Vec3 target, string id, string tell, string log)
        {
            st.Pending = true;
            st.PendingKind = kind;
            st.SentAt = now;
            st.Target = target;
            st.TargetId = id;
            if (kind == TripKind.Home) st.HomeSetOffFrom = p.Position;
            return new[] { RecallAction.Teleport(p.PlayerId, target, log), RecallAction.Tell(p.PlayerId, tell) };
        }

        /// <summary>
        /// The tombstone a trip goes to. Strictly a tombstone: the point is getting
        /// back to your things. The newest; with OncePerDeath on, the newest not yet
        /// visited, so a player can work through several in turn.
        /// </summary>
        public static DeathSpot? PickTombstone(IReadOnlyList<DeathSpot> mine, ICollection<string> used, bool oncePerDeath)
        {
            DeathSpot? best = null;
            foreach (var t in mine)
            {
                if (oncePerDeath && used.Contains(t.Id)) continue;
                if (best == null || t.WorldTicks > best.WorldTicks
                    || (t.WorldTicks == best.WorldTicks && string.CompareOrdinal(t.Id, best.Id) > 0))
                    best = t;
            }
            return best;
        }

        private static IEnumerable<RecallAction> ToTombstone(PlayerSnapshot p, State st, RecallRules rules, TimeSpan now, IWorldLookup world)
        {
            var mine = world.TombstonesOf(p.PlayerId);
            if (mine == null) return new[] { RecallAction.Tell(p.PlayerId, TryAgain) };
            var tomb = PickTombstone(mine, st.Used, rules.OncePerDeath);
            if (tomb == null)
            {
                if (mine.Count > 0)
                    return new[] { RecallAction.Tell(p.PlayerId, "You have already been back to each of your tombstones.") };
                // Plenty of players use the emote just to use it: only speak up when
                // there was a death to be confused about.
                return st.HasDeath
                    ? new[] { RecallAction.Tell(p.PlayerId, "No tombstone to go back to: it has been emptied, or nothing was dropped.") }
                    : Array.Empty<RecallAction>();
            }
            return Send(p, st, now, TripKind.Tombstone, tomb.Position.Up(LandAbove), tomb.Id,
                "Taking you back to your tombstone.", $"sending {p.Name} back to their tombstone, {tomb.Position}");
        }

        /// <summary>
        /// Home is the player's spawn point, which only their own game knows. The
        /// server goes by the newest evidence it has: where the game last respawned
        /// them, or a bed they have claimed since it last looked. Without either: the
        /// one bed they own, or the world's start if they own none. Several beds and
        /// no evidence: ask them to respawn once, rather than guess.
        /// </summary>
        private static IEnumerable<RecallAction> Home(PlayerSnapshot p, State st, RecallRules rules, TimeSpan now, IWorldLookup world)
        {
            var beds = world.BedsOf(p.PlayerId);
            if (beds == null) return new[] { RecallAction.Tell(p.PlayerId, TryAgain) };
            Baseline(st, beds, now);

            // The newest bed claimed since we started looking, unless two turned up at
            // once: then which one is the spawn is anyone's guess.
            BedSpot? newestBed = null;
            var newestBedAt = TimeSpan.MinValue;
            var tied = false;
            foreach (var b in beds)
            {
                var seen = st.BedSeen[b.Id];
                if (!seen.HasValue) continue;
                if (seen.Value > newestBedAt) { newestBed = b; newestBedAt = seen.Value; tied = false; }
                else if (seen.Value == newestBedAt) tied = true;
            }
            var respawnIsNewer = st.HasRespawn && (newestBed == null || st.RespawnSeen >= newestBedAt);

            Vec3 target;
            string where;
            if (respawnIsNewer && (st.RespawnBed.Length == 0 || st.BedSeen.ContainsKey(st.RespawnBed)))
            {
                target = st.RespawnAt.Up(LandAbove);
                where = "where they last respawned";
            }
            else if (respawnIsNewer)
            {
                // They respawned at a bed that is gone. The game forgets a spawn point
                // whose bed is gone (Game.FindBedNearby) and uses the world's start.
                return Start(p, st, rules, now, world);
            }
            else if (newestBed != null && !tied)
            {
                target = newestBed.Position.Up(LandAbove);
                where = "their bed";
            }
            else if (newestBed == null && beds.Count == 1)
            {
                target = beds[0].Position.Up(LandAbove);
                where = "their bed";
            }
            else if (beds.Count == 0)
            {
                return Start(p, st, rules, now, world);
            }
            else
            {
                return new[] { RecallAction.Tell(p.PlayerId,
                    "You have claimed beds in more than one place. Respawn once, and this will know which one is yours.") };
            }

            return GoHome(p, st, now, target, rules, $"sending {p.Name} home to {where}, {target}");
        }

        /// <summary>
        /// The trip home, unless they are standing at it: "Taking you home" to
        /// someone already there reads as the mod not listening.
        /// </summary>
        private static IEnumerable<RecallAction> GoHome(PlayerSnapshot p, State st, TimeSpan now, Vec3 target, RecallRules rules, string log) =>
            p.Position.DistanceTo(target) <= ArrivedWithin
                ? new[] { RecallAction.Tell(p.PlayerId, "You're already home.") }
                : Send(p, st, now, TripKind.Home, target, "", HomeTell(rules.WayBackFor), log);

        private static IEnumerable<RecallAction> Start(PlayerSnapshot p, State st, RecallRules rules, TimeSpan now, IWorldLookup world)
        {
            if (world.WorldStart is not Vec3 start)
                return new[] { RecallAction.Tell(p.PlayerId, "Could not find this world's starting point.") };
            var target = start.Up(LandAboveStart);
            return GoHome(p, st, now, target, rules, $"sending {p.Name} home to the world's starting point, {target}");
        }
    }
}
