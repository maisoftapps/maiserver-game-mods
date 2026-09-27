using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// Everything this mod reads from, and asks of, the game, in one place. No
    /// patches. It reads the server's own list of connections, and on the owner's
    /// request (RequestBox) kicks a connection or edits the game's own ban and
    /// admin lists, which the game then saves to its *list.txt files as its own
    /// console commands would. Four private members for that, found by name here
    /// and checked in Bind.
    /// </summary>
    internal static class GameBridge
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static FieldInfo? _adminList;
        private static FieldInfo? _bannedList;
        private static MethodInfo? _internalKick;
        private static MethodInfo? _sendAdminList;
        private static MethodInfo? _listContainsId;

        /// <summary>The build as the game reports it, e.g. "l-1.0.15".</summary>
        public static string Build => global::Version.GetVersionString(false);

        /// <summary>
        /// Every member used below, checked at startup, so a game update that moves
        /// one disables the mod at boot with the member's name, not mid-session.
        /// </summary>
        public static void Bind()
        {
            foreach (var name in new[] { "m_uid", "m_playerName", "m_socket", "m_characterID" })
                if (typeof(ZNetPeer).GetField(name) == null)
                    throw new MissingFieldException($"ZNetPeer.{name} not found in this game build");
            if (typeof(ZNet).GetMethod("GetPeers", Type.EmptyTypes) == null)
                throw new MissingMethodException("ZNet.GetPeers() not found in this game build");
            foreach (var name in new[] { "GetHostName", "GetEndPointString" })
                if (typeof(ISocket).GetMethod(name, Type.EmptyTypes) == null)
                    throw new MissingMethodException($"ISocket.{name}() not found in this game build");
            if (typeof(ZDOMan).GetMethod("GetZDO", new[] { typeof(ZDOID) }) == null)
                throw new MissingMethodException("ZDOMan.GetZDO(ZDOID) not found in this game build");
            // Checked here because a missing one would otherwise throw inside the
            // per-peer catch below, for every peer, and read as "nobody on".
            if (typeof(ZDOID).GetMethod("IsNone", Type.EmptyTypes) == null)
                throw new MissingMethodException("ZDOID.IsNone() not found in this game build");
            if (typeof(ZDO).GetMethod("GetLong", new[] { typeof(int), typeof(long) }) == null)
                throw new MissingMethodException("ZDO.GetLong(int, long) not found in this game build");
            if (typeof(ZDOMan).GetProperty("instance") == null && typeof(ZDOMan).GetField("instance") == null)
                throw new MissingMemberException("ZDOMan.instance not found in this game build");
            if (typeof(ZNet).GetProperty("instance") == null && typeof(ZNet).GetField("instance") == null)
                throw new MissingMemberException("ZNet.instance not found in this game build");
            if (typeof(ZNet).GetMethod("IsServer", Type.EmptyTypes) == null)
                throw new MissingMethodException("ZNet.IsServer() not found in this game build");
            _ = ZDOVars.s_playerID + typeof(ZSteamSocket).Name.Length + typeof(ZPlayFabSocket).Name.Length;

            // For the owner's requests. The public Kick(string) and Ban(string) look
            // a player up by CHARACTER NAME before their id (ZNet.InternalBan), and a
            // character name is the player's to choose; these go by connection and id.
            _adminList = ListField("m_adminList");
            _bannedList = ListField("m_bannedList");
            _internalKick = typeof(ZNet).GetMethod("InternalKick", Private, null, new[] { typeof(ZNetPeer) }, null)
                ?? throw new MissingMethodException("ZNet.InternalKick(ZNetPeer) not found in this game build");
            // Only RPC_PeerInfo calls it: without it a new admin's game learns at their next join.
            _sendAdminList = typeof(ZNet).GetMethod("SendAdminList", Private, null, Type.EmptyTypes, null)
                ?? throw new MissingMethodException("ZNet.SendAdminList() not found in this game build");
            // The game's own "is this id on this list", Steam's bare form and its
            // other platform forms included; asked after every change.
            _listContainsId = typeof(ZNet).GetMethod("ListContainsId", Private, null, new[] { typeof(SyncedList), typeof(string) }, null);
            if (_listContainsId == null || _listContainsId.ReturnType != typeof(bool))
                throw new MissingMethodException("ZNet.ListContainsId(SyncedList, string) not found in this game build");
            if (typeof(ZNet).GetMethod("GetPeer", new[] { typeof(long) }) == null)
                throw new MissingMethodException("ZNet.GetPeer(long) not found in this game build");
            if (typeof(ZNet).GetMethod("IsAdmin", new[] { typeof(string) }) == null)
                throw new MissingMethodException("ZNet.IsAdmin(string) not found in this game build");
            foreach (var name in new[] { "Add", "Remove", "Contains" })
                if (typeof(SyncedList).GetMethod(name, new[] { typeof(string) }) == null)
                    throw new MissingMethodException($"SyncedList.{name}(string) not found in this game build");
        }

        private static FieldInfo ListField(string name)
        {
            var f = typeof(ZNet).GetField(name, Private);
            if (f == null || f.FieldType != typeof(SyncedList))
                throw new MissingFieldException($"ZNet.{name} (a SyncedList) not found in this game build");
            return f;
        }

        private static FieldInfo? _lobby;
        private static FieldInfo? _lobbyState;
        private static PropertyInfo? _joinCode;

        /// <summary>
        /// The crossplay session, for the join code. Separate from Bind: a build
        /// that moved it costs the join code only. The instance is read from its
        /// field, never ZPlayFabMatchmaking.instance, whose getter creates one.
        /// </summary>
        public static void BindSession()
        {
            var t = typeof(ZPlayFabMatchmaking);
            _lobby = t.GetField("m_instance", BindingFlags.Static | BindingFlags.NonPublic);
            if (_lobby == null || _lobby.FieldType != t)
                throw new MissingFieldException("ZPlayFabMatchmaking.m_instance not found in this game build");
            _lobbyState = t.GetField("m_state", Private);
            if (_lobbyState == null || !_lobbyState.FieldType.IsEnum)
                throw new MissingFieldException("ZPlayFabMatchmaking.m_state not found in this game build");
            if (Enum.GetNames(_lobbyState.FieldType).All(n => n != "Active"))
                throw new MissingFieldException("ZPlayFabMatchmaking's session has no Active state in this game build");
            _joinCode = t.GetProperty("JoinCode", BindingFlags.Static | BindingFlags.Public);
            if (_joinCode == null || _joinCode.PropertyType != typeof(string))
                throw new MissingMemberException("ZPlayFabMatchmaking.JoinCode not found in this game build");
        }

        /// <summary>
        /// The crossplay session's state ("active", "creating", "regeneratejoincode";
        /// "" with no session: crossplay off, or not registered yet) and its join
        /// code, only while it is active: the code players can use right now. The
        /// game makes a new code when its first is taken, so it is read fresh.
        /// </summary>
        public static (string Session, string JoinCode) Session()
        {
            if (_lobby == null) return ("", "");
            var lobby = _lobby.GetValue(null);
            if (lobby == null) return ("", "");
            var state = _lobbyState!.GetValue(lobby)!.ToString();
            if (state == "Uninitialized") return ("", "");
            var code = state == "Active" ? _joinCode!.GetValue(null) as string ?? "" : "";
            return (state.ToLowerInvariant(), code);
        }

        /// <summary>The owner's requests, carried out through the game's own lists and kick.</summary>
        public static IServerActions Actions { get; } = new GameActions();

        private sealed class GameActions : IServerActions
        {
            private static SyncedList List(GameList which) =>
                (SyncedList)(which == GameList.Admin ? _adminList : _bannedList)!.GetValue(ZNet.instance);

            // Only the socket's ids: a kick must not fail because a character
            // lookup (which Read also does) threw for this one peer.
            public PeerIdentity? IdentityOf(long peer)
            {
                var p = ZNet.instance.GetPeer(peer);
                if (p == null || p.m_uid == 0) return null;
                var (platformId, networkId) = IdsOf(p.m_socket);
                return new PeerIdentity(platformId, networkId, TrustKeyOf(p.m_socket));
            }

            public bool Kick(long peer)
            {
                var p = ZNet.instance.GetPeer(peer);
                if (p == null || p.m_uid == 0) return false;
                _internalKick!.Invoke(ZNet.instance, new object[] { p });
                return true;
            }

            // Always through SyncedList.Add, which reloads the file first and skips
            // an exact copy: the list in memory can be 10 s behind a hand edit.
            // Listed (the game's own check) then says whether it counts; the
            // pre-check only picks the wording.
            public bool Add(GameList which, string target)
            {
                var was = Listed(which, target);
                List(which).Add(target);
                return !was;
            }

            // Remove loads the file fresh and takes one copy; a hand-edited list can
            // hold several, and a Steam id also bare ("7656…"), which the game
            // counts as the same person. After a Remove the list in memory is the
            // file's, so Contains is current. Listed afterwards is the real answer;
            // the return value only picks the wording.
            public bool Remove(GameList which, string target)
            {
                var was = Listed(which, target);
                var list = List(which);
                foreach (var form in Forms(target))
                    for (var i = 0; i < 16; i++)
                    {
                        list.Remove(form);
                        if (!list.Contains(form)) break;
                    }
                return was;
            }

            public bool Listed(GameList which, string target) =>
                (bool)_listContainsId!.Invoke(ZNet.instance, new object[] { List(which), target });

            public void SendAdminList() => _sendAdminList!.Invoke(ZNet.instance, null);

            private static IEnumerable<string> Forms(string target) =>
                target.StartsWith("Steam_", StringComparison.Ordinal)
                    ? new[] { target, target.Substring("Steam_".Length) }
                    : new[] { target };
        }

        /// <summary>A dedicated server, or a player hosting, that is up.</summary>
        public static bool ServerReady => ZNet.instance != null && ZNet.instance.IsServer();

        /// <summary>
        /// Every connection that has finished joining: RPC_PeerInfo sets m_uid only
        /// after every check (version, lists, ticket, password), in the same block
        /// as the name. A peer that fails one never gets a uid. The name is the
        /// player's own and may be empty, so it is not a test of anything.
        /// </summary>
        /// <param name="failed">Called once per peer that could not be read; the rest are still returned.</param>
        /// <exception cref="InvalidOperationException">Every joined peer failed: that is a broken build, not an empty server.</exception>
        /// <param name="trusted">Is this trust key on the trusted list?</param>
        public static List<PlayerSeen> Players(Action<Exception> failed, Func<string, bool> trusted)
        {
            var joined = 0;
            Exception? first = null;
            var players = new List<PlayerSeen>();
            foreach (var peer in ZNet.instance.GetPeers())
            {
                if (peer == null || peer.m_uid == 0) continue;
                joined++;
                try
                {
                    players.Add(Read(peer, trusted));
                }
                catch (Exception e)
                {
                    // Much of a peer is the player's to say. One odd peer must not
                    // take the list down for everyone.
                    first ??= e;
                    failed(e);
                }
            }
            // Carries the first cause, so the disabled: line names what broke.
            if (joined > 0 && players.Count == 0)
                throw new InvalidOperationException(
                    $"none of the {joined} player(s) on could be read: {first!.GetType().Name}: {first.Message}", first);
            return players;
        }

        private static PlayerSeen Read(ZNetPeer peer, Func<string, bool> trusted)
        {
            var socket = peer.m_socket;
            var steam = socket is ZSteamSocket;
            var playfab = socket is ZPlayFabSocket;
            var (host, networkId) = IdsOf(socket);
            // As the game decides it for this connection's server commands: by the
            // id its socket reports, which on crossplay is the player's own claim.
            var admin = (steam || playfab) && ZNet.instance.IsAdmin(socket!.GetHostName() ?? "");
            return new PlayerSeen(peer.m_uid, peer.m_playerName ?? "", host,
                // RPC_PeerInfo verifies a Steam session ticket against a Steam
                // socket's id; a crossplay server listens on PlayFab alone.
                steam, networkId, PlayerIdOf(peer), admin, TrustKeyOf(socket) is { Length: > 0 } key && trusted(key));
        }

        /// <summary>
        /// What trust records for a connection (TrustKeys): the PlayFab account the
        /// network connected on crossplay, the SteamID on a Steam connection (the
        /// game checks its ticket before the password). Empty for anything else.
        /// Used at the handshake too, before the game knows anything else of them.
        /// </summary>
        public static string TrustKeyOf(ISocket? socket)
        {
            if (socket is ZPlayFabSocket) return IdsOf(socket).NetworkId;
            if (socket is ZSteamSocket)
            {
                var host = IdsOf(socket).PlatformId;
                return TrustKeys.IsKey(host) ? host : "";
            }
            return "";
        }

        /// <summary>The platform id (as the game's lists hold it) and network id of a connection's socket.</summary>
        private static (string PlatformId, string NetworkId) IdsOf(ISocket? socket)
        {
            var steam = socket is ZSteamSocket;
            var playfab = socket is ZPlayFabSocket;
            // ZSteamSocket.GetHostName is the bare SteamID; a crossplay server says
            // "Steam_…" for the same person. The game treats both as one
            // (ZNet.ListContainsId), so one form here. Any other socket type (none
            // listens on a server in l-1.0.16) could answer with an address, which
            // is not ours to write down.
            var host = steam || playfab ? socket!.GetHostName() ?? "" : "";
            if (steam && host.Length > 0 && !host.StartsWith("Steam_", StringComparison.Ordinal)) host = "Steam_" + host;
            // "playfab/" + the entity id of the PlayFabPlayer the Party network
            // connected (ZPlayFabSocket's server-side constructor); never the
            // client-sent m_playfabId.
            var endpoint = playfab ? socket!.GetEndPointString() ?? "" : "";
            var networkId = endpoint.StartsWith("playfab/", StringComparison.Ordinal) && endpoint.Length > "playfab/".Length ? endpoint : "";
            return (host, networkId);
        }

        /// <summary>
        /// The character's player id, from its world object. ZNetPeer.m_playerID
        /// looks like it but is never set in l-1.0.15 (nothing sends its RPC).
        /// </summary>
        private static long PlayerIdOf(ZNetPeer peer)
        {
            if (peer.m_characterID.IsNone()) return 0;
            var zdo = ZDOMan.instance?.GetZDO(peer.m_characterID);
            return zdo?.GetLong(ZDOVars.s_playerID) ?? 0;
        }
    }
}
