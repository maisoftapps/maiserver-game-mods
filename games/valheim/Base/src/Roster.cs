using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MaiServer.Valheim.Base
{
    /// <summary>One connected player, as the server sees them. Plain data, so the logic tests without the game.</summary>
    internal sealed class PlayerSeen
    {
        public PlayerSeen(long peer, string name, string platformId, bool platformIdVerified, string networkId, long playerId)
        {
            Peer = peer;
            Name = name;
            PlatformId = platformId;
            PlatformIdVerified = platformIdVerified;
            NetworkId = networkId;
            PlayerId = playerId;
        }

        /// <summary>This connection's id. A reconnect is a new one.</summary>
        public long Peer { get; }
        /// <summary>The character's name. The player's game says what it is.</summary>
        public string Name { get; }
        /// <summary>
        /// "Steam_7656…", "Xbox_…": what the game's own ban, admin and permitted
        /// lists hold. Verified only where the game verifies it: a Steam
        /// connection checks a session ticket; a crossplay one takes the player's
        /// game at its word.
        /// </summary>
        public string PlatformId { get; }
        public bool PlatformIdVerified { get; }
        /// <summary>
        /// "playfab/…" on a crossplay server: the account PlayFab's own network
        /// connected, which the player's game does not get to choose. Empty
        /// otherwise.
        /// </summary>
        public string NetworkId { get; }
        /// <summary>The character's player id (the one tombstones and beds are owned by), 0 until known.</summary>
        public long PlayerId { get; }

        internal bool SameAs(PlayerSeen o) =>
            Name == o.Name && PlatformId == o.PlatformId && PlatformIdVerified == o.PlatformIdVerified
            && NetworkId == o.NetworkId && PlayerId == o.PlayerId;

        internal string ToJson() => Json.Obj(
            ("name", Json.Str(Name)),
            ("platformId", Json.Str(PlatformId)),
            ("platformIdVerified", Json.Bool(PlatformIdVerified)),
            ("networkId", Json.Str(NetworkId)),
            ("playerId", Json.Num(PlayerId)),
            ("peer", Json.Num(Peer)));
    }

    /// <summary>
    /// Who is on, as a stream of events a host can read by machine: "join" and
    /// "leave" as they happen, and "players", the whole list, whenever it changes
    /// and at least every <see cref="ListEvery"/>, so a reader that missed the
    /// start still learns the truth within that time.
    ///
    /// Version 1 of the event format. A field is only ever added, never renamed
    /// or repurposed; a change of meaning is a new "v".
    /// </summary>
    internal sealed class Roster
    {
        public const int FormatVersion = 1;

        private readonly Dictionary<long, PlayerSeen> _on = new Dictionary<long, PlayerSeen>();
        private TimeSpan? _lastList;

        public Roster(TimeSpan listEvery) => ListEvery = listEvery;

        public TimeSpan ListEvery { get; set; }

        /// <param name="now">A steady clock, for the list's cadence.</param>
        /// <param name="utc">Wall time, written into each event.</param>
        public List<string> Update(IEnumerable<PlayerSeen> connected, TimeSpan now, DateTime utc)
        {
            var events = new List<string>();
            var at = utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            var seen = new Dictionary<long, PlayerSeen>();
            foreach (var p in connected) seen[p.Peer] = p;

            var changed = false;
            foreach (var gone in _on.Keys.Where(k => !seen.ContainsKey(k)).OrderBy(k => k).ToList())
            {
                events.Add(Event("leave", at, ("player", _on[gone].ToJson())));
                _on.Remove(gone);
                changed = true;
            }
            foreach (var p in seen.Values.OrderBy(p => p.Peer))
            {
                if (!_on.TryGetValue(p.Peer, out var was))
                {
                    events.Add(Event("join", at, ("player", p.ToJson())));
                    changed = true;
                }
                else if (!was.SameAs(p))
                {
                    // Something learned later, like the player id once the character spawns.
                    changed = true;
                }
                _on[p.Peer] = p;
            }

            if (changed || _lastList == null || now - _lastList.Value >= ListEvery)
            {
                var list = _on.Values.OrderBy(p => p.Peer).Select(p => p.ToJson());
                events.Add(Event("players", at, ("count", Json.Num(_on.Count)), ("players", Json.Arr(list))));
                _lastList = now;
            }
            return events;
        }

        private static string Event(string type, string at, params (string, string)[] fields)
        {
            var all = new List<(string, string)> { ("v", Json.Num(FormatVersion)), ("type", Json.Str(type)), ("at", Json.Str(at)) };
            all.AddRange(fields);
            return Json.Obj(all.ToArray());
        }
    }
}
