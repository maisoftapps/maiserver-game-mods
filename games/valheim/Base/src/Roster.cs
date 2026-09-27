using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MaiServer.Valheim.Base
{
    /// <summary>One connected player, as the server sees them this moment. Plain data, so the logic tests without the game.</summary>
    internal sealed class PlayerSeen
    {
        public PlayerSeen(long peer, string name, string platformId, bool platformIdVerified, string networkId, long playerId, bool admin = false, bool trusted = false)
        {
            Admin = admin;
            Trusted = trusted;
            Peer = peer;
            Name = name;
            PlatformId = platformId;
            PlatformIdVerified = platformIdVerified;
            NetworkId = networkId;
            PlayerId = playerId;
        }

        /// <summary>This connection's id, as the player's game chose it. A reconnect is a new one.</summary>
        public long Peer { get; }
        /// <summary>The character's name, as the player's game says. May be empty.</summary>
        public string Name { get; }
        /// <summary>
        /// "Steam_7656…", "Xbox_…": what the game's ban, admin and permitted lists
        /// hold. Verified only where the game verifies it: a Steam connection
        /// checks a session ticket; a crossplay one takes the player's game at its
        /// word, and the game lets it change the claim mid-session.
        /// </summary>
        public string PlatformId { get; }
        public bool PlatformIdVerified { get; }
        /// <summary>
        /// "playfab/…" on a crossplay server: the PlayFab account the network
        /// connected, which the player's game cannot choose. It proves "the same
        /// account as before", not who someone is: anyone can make accounts.
        /// Empty otherwise.
        /// </summary>
        public string NetworkId { get; }
        /// <summary>The character's player id (what tombstones and beds are owned by), 0 until they spawn.</summary>
        public long PlayerId { get; }
        /// <summary>On the game's admin list, as the game checks it for this connection.</summary>
        public bool Admin { get; }
        /// <summary>The account this connection came in on is trusted: its next join skips the password.</summary>
        public bool Trusted { get; }
    }

    /// <summary>
    /// Who is on, as the status file a host reads: the whole list, rewritten when
    /// it changes and at least every <see cref="WriteEvery"/>, so "at" also says
    /// the mod is alive.
    ///
    /// A FILE, NOT CONSOLE LINES. Players control text the game prints to the
    /// console (a character name, a crossplay platform id), and a line break in
    /// it prints a forged line of anyone's choosing. Only this mod writes the file.
    ///
    /// Version 1 of the format. A field is only ever added, never renamed or
    /// repurposed; a change of meaning is a new "v". Ids are strings: a 64-bit
    /// number does not survive a JavaScript reader.
    /// </summary>
    internal sealed class Roster
    {
        public const int FormatVersion = 1;

        private sealed class Tracked
        {
            public Tracked(PlayerSeen now, string joinedAt)
            {
                Now = now;
                JoinedAt = joinedAt;
                PlatformIdFirstSeen = now.PlatformId;
            }

            public PlayerSeen Now;
            public readonly string JoinedAt;
            public readonly string PlatformIdFirstSeen;
            /// <summary>The game clears the character id between a death and the respawn; keep the last one.</summary>
            public long LastPlayerId;
        }

        private Dictionary<long, Tracked> _on = new Dictionary<long, Tracked>();
        private TimeSpan? _lastWrite;
        private string? _lastPlayers;
        // What Update last handed out, recorded as written only once Written() says so.
        private string? _pendingPlayers;
        private TimeSpan _pendingAt;

        public Roster(TimeSpan writeEvery) => WriteEvery = writeEvery;

        public TimeSpan WriteEvery { get; set; }

        /// <summary>
        /// Whether this mod is carrying out the host's requests (kick, ban, admin)
        /// right now: its version has them, they are allowed, and they have not
        /// stopped. Written as "requests", so a host never waits on a mod that
        /// will not answer.
        /// </summary>
        public bool TakingRequests { get; set; }

        /// <summary>
        /// Whether trusted players skip the password right now: switched on, and the
        /// game's join hooked. Written as "trust", true or false, so its presence also
        /// says this mod knows the trusted list (untrust works either way). A host
        /// should offer Trust only while it and "requests" are both true.
        /// </summary>
        public bool TrustWorking { get; set; }

        /// <summary>The crossplay session: "active", "creating" and so on, or "" with none. Written as "session".</summary>
        public string Session { get; set; } = "";

        /// <summary>
        /// This mod can read the session on this build. Off, "session" and
        /// "joinCode" are left out of the file, so a host falls back to what it
        /// did before rather than taking "" for "no session".
        /// </summary>
        public bool SessionKnown { get; set; }

        /// <summary>
        /// The join code players can use now: only while the session is active,
        /// otherwise "". Digits, as the game makes them; anything else is not
        /// written. Written as "joinCode".
        /// </summary>
        public string JoinCode
        {
            get => _joinCode;
            set => _joinCode = value != null && JoinCodePattern.IsMatch(value) ? value : "";
        }

        private string _joinCode = "";
        private static readonly System.Text.RegularExpressions.Regex JoinCodePattern =
            new System.Text.RegularExpressions.Regex("^[0-9]{4,10}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>Forget everyone: after the mod was switched off, or the server went away.</summary>
        public void Reset()
        {
            _on = new Dictionary<long, Tracked>();
            _lastWrite = null;
            _lastPlayers = null;
            _pendingPlayers = null;
        }

        /// <summary>
        /// The contents Update last returned reached the disk. Until then the same
        /// list is still due, so a write that failed is tried again next look.
        /// </summary>
        public void Written()
        {
            if (_pendingPlayers == null) return;
            _lastPlayers = _pendingPlayers;
            _lastWrite = _pendingAt;
            _pendingPlayers = null;
        }

        /// <summary>The file's new contents when it is due to be written, or null when not.</summary>
        /// <param name="now">A steady clock, for the cadence.</param>
        /// <param name="utc">Wall time, written into the file.</param>
        /// <param name="unreadable">Players who are on but could not be read, so a reader knows the list is short.</param>
        public string? Update(IEnumerable<PlayerSeen> connected, TimeSpan now, DateTime utc, int unreadable = 0)
        {
            var at = Stamp(utc);
            var seen = new Dictionary<long, PlayerSeen>();
            foreach (var p in connected) seen[p.Peer] = p;
            foreach (var gone in _on.Keys.Where(k => !seen.ContainsKey(k)).ToList()) _on.Remove(gone);
            foreach (var p in seen.Values)
            {
                if (_on.TryGetValue(p.Peer, out var t)) t.Now = p;
                else _on[p.Peer] = t = new Tracked(p, at);
                if (p.PlayerId != 0) t.LastPlayerId = p.PlayerId;
            }

            // Everything the file says except the time: a change to any of it is due at once.
            var players = Json.Arr(_on.OrderBy(kv => kv.Key).Select(kv => PlayerJson(kv.Value)))
                + "/" + unreadable + "/" + (long)WriteEvery.TotalSeconds + "/" + TakingRequests + "/" + TrustWorking + "/" + SessionKnown + "/" + Session + "/" + JoinCode;
            if (players == _lastPlayers && _lastWrite != null && now - _lastWrite.Value < WriteEvery) return null;
            _pendingPlayers = players;
            _pendingAt = now;
            var fields = new List<(string, string)>
            {
                ("v", Json.Num(FormatVersion)),
                ("at", Json.Str(at)),
                ("writeEverySeconds", Json.Num((long)WriteEvery.TotalSeconds)),
                ("reporting", Json.Bool(true)),
                ("requests", Json.Bool(TakingRequests)),
                ("trust", Json.Bool(TrustWorking)),
            };
            if (SessionKnown)
            {
                fields.Add(("session", Json.Str(Session)));
                fields.Add(("joinCode", Json.Str(JoinCode)));
            }
            fields.Add(("count", Json.Num(_on.Count)));
            fields.Add(("unreadable", Json.Num(unreadable)));
            fields.Add(("players", Json.Arr(_on.OrderBy(kv => kv.Key).Select(kv => PlayerJson(kv.Value)))));
            return Json.Obj(fields.ToArray());
        }

        /// <summary>The file when the mod stops reporting: switched off, or the server shutting down.</summary>
        public string Stopped(DateTime utc) => Json.Obj(
            ("v", Json.Num(FormatVersion)),
            ("at", Json.Str(Stamp(utc))),
            ("writeEverySeconds", Json.Num((long)WriteEvery.TotalSeconds)),
            ("reporting", Json.Bool(false)),
            ("requests", Json.Bool(false)),
            ("trust", Json.Bool(false)),
            ("session", Json.Str("")),
            ("joinCode", Json.Str("")),
            ("count", Json.Num(0)),
            ("unreadable", Json.Num(0)),
            ("players", Json.Arr(Array.Empty<string>())));

        private static string Stamp(DateTime utc) =>
            utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        private static string PlayerJson(Tracked t) => Json.Obj(
            ("peer", Json.Str(Json.Num(t.Now.Peer))),
            ("name", Json.Str(t.Now.Name)),
            ("platformId", Json.Str(t.Now.PlatformId)),
            ("platformIdVerified", Json.Bool(t.Now.PlatformIdVerified)),
            // The game lets a crossplay player change their claimed id mid-session,
            // and checks admin rights against the current one. The first value this
            // mod saw is kept alongside; it is not necessarily the one checked at
            // the password (that moment is up to a second earlier).
            ("platformIdFirstSeen", Json.Str(t.PlatformIdFirstSeen)),
            ("networkId", Json.Str(t.Now.NetworkId)),
            ("playerId", Json.Str(t.LastPlayerId == 0 ? "" : Json.Num(t.LastPlayerId))),
            ("joinedAt", Json.Str(t.JoinedAt)),
            ("admin", Json.Bool(t.Now.Admin)),
            ("trusted", Json.Bool(t.Now.Trusted)));
    }
}
