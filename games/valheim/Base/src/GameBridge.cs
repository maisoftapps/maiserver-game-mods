using System.Collections.Generic;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// Everything this mod reads from the game, in one place. Public members only,
    /// and no patches: it reads the server's own list of connections, so a game
    /// update has little to move out from under it.
    /// </summary>
    internal static class GameBridge
    {
        /// <summary>The build as the game reports it, e.g. "l-1.0.15".</summary>
        public static string Build => global::Version.GetVersionString(false);

        /// <summary>A dedicated server, or a player hosting, that is up.</summary>
        public static bool ServerReady => ZNet.instance != null && ZNet.instance.IsServer();

        /// <summary>
        /// Every connection that has finished joining: the game has its name, which
        /// arrives with the player's peer info, after the password check.
        /// </summary>
        public static List<PlayerSeen> Players()
        {
            var players = new List<PlayerSeen>();
            foreach (var peer in ZNet.instance.GetPeers())
            {
                if (peer == null || peer.m_uid == 0 || string.IsNullOrEmpty(peer.m_playerName)) continue;
                var socket = peer.m_socket;
                // ZPlayFabSocket.GetEndPointString is "playfab/" + the PlayFab entity id
                // the Party network connected (set in its PlayFabPlayer constructor).
                // A Steam socket's is an address, which is not ours to log.
                var endpoint = socket?.GetEndPointString() ?? "";
                players.Add(new PlayerSeen(
                    peer.m_uid,
                    peer.m_playerName,
                    socket?.GetHostName() ?? "",
                    // RPC_PeerInfo verifies a Steam session ticket against the socket's
                    // Steam id; a PlayFab socket's platform id is the client's say-so.
                    socket is ZSteamSocket,
                    endpoint.StartsWith("playfab/", System.StringComparison.Ordinal) ? endpoint : "",
                    peer.m_playerID));
            }
            return players;
        }
    }
}
