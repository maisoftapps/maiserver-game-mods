using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// What a trusted player is known by: the account their game connected with,
    /// never anything their game merely says.
    ///
    ///   playfab/&lt;id&gt;   on a crossplay server: the PlayFab account the network
    ///                   connected (ZPlayFabSocket.GetEndPointString). The player's
    ///                   game cannot choose it; anyone can make a new one, so it
    ///                   proves "the same account as when you trusted them".
    ///   Steam_&lt;id&gt;     on a Steam connection (crossplay off): the SteamID, which the
    ///                   game checks with a session ticket before the password.
    ///
    /// Never a crossplay platform id ("Steam_…" or "Xbox_…" claimed by the
    /// player's own game): anyone can claim anyone's.
    /// </summary>
    internal static class TrustKeys
    {
        public static readonly Regex Pattern = new Regex("^(playfab/[A-Za-z0-9]{1,64}|Steam_[0-9]{1,20})\\z", RegexOptions.CultureInvariant);

        public static bool IsKey(string? s) => s != null && Pattern.IsMatch(s);
    }

    /// <summary>The players trusted to join without the password. The real one is <see cref="TrustFile"/>.</summary>
    internal interface ITrustList
    {
        bool Contains(string key);
        /// <summary>False when it was already there.</summary>
        bool Add(string key);
        /// <summary>Takes every copy. False when none was there.</summary>
        bool Remove(string key);
    }

    /// <summary>
    /// BepInEx/maiServer/trusted.txt: one key per line (<see cref="TrustKeys"/>),
    /// "//" lines are comments. Not the game's permitted list: that one is an
    /// allow-list, and a single entry on it refuses everyone else.
    ///
    /// Held in memory, so the join path never touches the disk. The file is read
    /// again when it changes (a hand edit counts within a second), and read fresh
    /// before every change, so a hand edit is never written over. A line that is
    /// not a key counts for nothing and is kept as it is.
    /// </summary>
    internal sealed class TrustFile : ITrustList
    {
        private const string Header =
            "// Players who join this server without its password, one per line, added and\n" +
            "// removed by your host's app (maiServer Base). Each line is the account their\n" +
            "// game connected with: playfab/<id> on a crossplay server, Steam_<id> otherwise.\n";

        private readonly string _path;
        private HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);
        // The text last read or written. Compared whole, not by time and length: a
        // hand edit swapping one 16-character id for another, within the second,
        // changes neither.
        private string? _seen;

        public TrustFile(string bepInExRoot) => _path = Path.Combine(Path.Combine(bepInExRoot, "maiServer"), "trusted.txt");

        public string Location => _path;

        public int Count => _keys.Count;

        public bool Contains(string key) => _keys.Contains(key);

        /// <summary>Read the file again (it is small), and take it if it changed. No file is nobody trusted.</summary>
        /// <exception cref="IOException">It is there but cannot be read; the last list read stays.</exception>
        public void Refresh()
        {
            if (!File.Exists(_path))
            {
                _keys = new HashSet<string>(StringComparer.Ordinal);
                _seen = null;
                return;
            }
            var text = File.ReadAllText(_path);
            if (text == _seen) return;
            Load(Lines(text));
            _seen = text;
        }

        private static IEnumerable<string> Lines(string text) => text.Split('\n').Select(l => l.TrimEnd('\r'));

        public bool Add(string key)
        {
            if (!TrustKeys.IsKey(key)) throw new ArgumentException("not a trust key", nameof(key));
            var lines = Fresh();
            if (lines.Any(l => l.Trim() == key)) return false;
            if (lines.Count == 0) lines.AddRange(Header.TrimEnd('\n').Split('\n'));
            lines.Add(key);
            Write(lines);
            return true;
        }

        public bool Remove(string key)
        {
            var lines = Fresh();
            var kept = lines.Where(l => l.Trim() != key).ToList();
            if (kept.Count == lines.Count) return false;
            Write(kept);
            return true;
        }

        private List<string> Fresh()
        {
            var text = File.Exists(_path) ? File.ReadAllText(_path) : "";
            var lines = text.Length == 0 ? new List<string>() : Lines(text.EndsWith("\n", StringComparison.Ordinal) ? text.Substring(0, text.Length - 1) : text).ToList();
            Load(lines);
            return lines;
        }

        private void Load(IEnumerable<string> lines) =>
            _keys = new HashSet<string>(lines.Select(l => l.Trim()).Where(TrustKeys.IsKey), StringComparer.Ordinal);

        // Replaced whole, like status.json. The list in memory is the one written:
        // a failed write throws before it changes, and the next Refresh reads the
        // disk anyway.
        private void Write(List<string> lines)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            var text = string.Join("\n", lines) + "\n";
            File.WriteAllText(tmp, text);
            if (File.Exists(_path)) File.Replace(tmp, _path, null);
            else File.Move(tmp, _path);
            Load(lines);
            _seen = text;
        }
    }

    /// <summary>
    /// Whether a connection skips the password. Two moments, both in the game's
    /// own join, both on the main thread:
    ///
    /// 1. The handshake, where the game tells the player's game whether to show
    ///    its password box. A trusted account is told no, and the connection is
    ///    remembered as waived.
    /// 2. The player's reply (RPC_PeerInfo), where the game compares the password
    ///    hash it sent, now empty. Accepted without one only for the connection
    ///    waived at its own handshake (the same ZRpc object), its account still
    ///    trusted, within <see cref="WaiverLasts"/>. By the connection, not by
    ///    reading its socket again: other mods (ServerSync, inside many Valheim
    ///    mods) wrap a connection's socket at this moment, and the wrapper need
    ///    not answer as the socket did. A connection's account cannot change.
    ///
    /// Everything else, the ban list and the permitted list and the Steam ticket
    /// included, the game checks as always, and before the password.
    /// </summary>
    internal sealed class TrustGate
    {
        public static readonly TimeSpan WaiverLasts = TimeSpan.FromMinutes(2);
        private const int MaxWaived = 256;

        private readonly ITrustList _list;
        // Keyed by the connection's ZRpc, which compares by reference.
        private readonly Dictionary<object, (string Key, DateTime At)> _waived = new Dictionary<object, (string, DateTime)>();

        public TrustGate(ITrustList list) => _list = list;

        /// <summary>Off: nobody skips the password, and nothing more is remembered.</summary>
        public bool On
        {
            get => _on;
            set
            {
                _on = value;
                if (!value) _waived.Clear();
            }
        }

        private bool _on;

        public int Waiting => _waived.Count;

        /// <summary>At the handshake: tell this connection's game it needs no password?</summary>
        public bool Handshake(object connection, string key, DateTime utcNow)
        {
            Prune(utcNow);
            _waived.Remove(connection);
            if (!On || !TrustKeys.IsKey(key) || !_list.Contains(key)) return false;
            if (_waived.Count >= MaxWaived) return false;
            _waived[connection] = (key, utcNow);
            return true;
        }

        /// <summary>
        /// At the player's reply: accept it without the password? The account the
        /// connection was waived as, or null. Kept for the waiver's life, not used
        /// up: a mod that delays the reply and runs it again must not turn a
        /// trusted player's empty password into "wrong password" (they would never
        /// be shown the box).
        /// </summary>
        public string? PeerInfo(object connection, DateTime utcNow)
        {
            if (!_waived.TryGetValue(connection, out var w)) return null;
            return On && utcNow - w.At <= WaiverLasts && utcNow >= w.At && _list.Contains(w.Key) ? w.Key : null;
        }

        /// <summary>Forget every waiver: trusted joins were switched off.</summary>
        public void Clear() => _waived.Clear();

        private void Prune(DateTime utcNow)
        {
            foreach (var old in _waived.Where(kv => utcNow - kv.Value.At > WaiverLasts || utcNow < kv.Value.At).Select(kv => kv.Key).ToList())
                _waived.Remove(old);
        }
    }
}
