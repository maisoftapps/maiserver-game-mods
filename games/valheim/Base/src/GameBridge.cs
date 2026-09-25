using System;
using System.Collections.Generic;
using System.Reflection;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// Everything this mod reads from the game, in one place. Public members only,
    /// and no patches: it reads the server's own list of connections.
    /// </summary>
    internal static class GameBridge
    {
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
        public static List<PlayerSeen> Players(Action<Exception> failed)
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
                    players.Add(Read(peer));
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

        private static PlayerSeen Read(ZNetPeer peer)
        {
            var socket = peer.m_socket;
            var steam = socket is ZSteamSocket;
            var playfab = socket is ZPlayFabSocket;
            // ZSteamSocket.GetHostName is the bare SteamID; a crossplay server says
            // "Steam_…" for the same person. The game treats both as one
            // (ZNet.ListContainsId), so one form here. Any other socket type (none
            // listens on a server in l-1.0.15) could answer with an address, which
            // is not ours to write down.
            var host = steam || playfab ? socket!.GetHostName() ?? "" : "";
            if (steam && host.Length > 0 && !host.StartsWith("Steam_", StringComparison.Ordinal)) host = "Steam_" + host;
            // "playfab/" + the entity id of the PlayFabPlayer the Party network
            // connected (ZPlayFabSocket's server-side constructor); never the
            // client-sent m_playfabId.
            var endpoint = playfab ? socket!.GetEndPointString() ?? "" : "";
            var networkId = endpoint.StartsWith("playfab/", StringComparison.Ordinal) && endpoint.Length > "playfab/".Length ? endpoint : "";
            return new PlayerSeen(peer.m_uid, peer.m_playerName ?? "", host,
                // RPC_PeerInfo verifies a Steam session ticket against a Steam
                // socket's id; a crossplay server listens on PlayFab alone.
                steam, networkId, PlayerIdOf(peer));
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
