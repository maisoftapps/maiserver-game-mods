using System;
using System.Collections.Generic;
using UnityEngine;

namespace MaiServer.Valheim.DeathRecall
{
    /// <summary>
    /// Everything this mod touches in the game. All of it is public API or a
    /// routed RPC the vanilla client already registers, read from the game's IL
    /// (l-1.0.15), so players install nothing:
    ///
    /// - A player's character is a ZDO the server holds a copy of. Player.OnDeath
    ///   sets ZDOVars.s_dead on it and the body stays for the few seconds before
    ///   Game.RequestRespawn, so the server sees where the death happened.
    ///   Player.StartEmote bumps s_emoteID and writes s_emote as the Emotes name
    ///   lower-cased ("cry").
    /// - Character.Awake registers "RPC_TeleportTo" (Vector3, Quaternion, bool) on
    ///   every character. Its owner, the player's own game, calls
    ///   Player.TeleportTo, which is exactly what the game does when one machine
    ///   teleports a character another machine owns. A distant teleport waits for
    ///   the area to load, then ZoneSystem.FindFloor puts the player on the ground.
    ///   It does NOT check the player's inventory, and the server never sees
    ///   inventories, so the portal rule about ore and metal cannot apply here.
    /// - Player.Awake registers "Message" (int type, string text, int amount),
    ///   which shows text on that player's screen.
    /// </summary>
    internal static class GameBridge
    {
        private const int CenterMessage = 2; // MessageHud.MessageType.Center

        /// <summary>The build as the game reports it, e.g. "l-1.0.15".</summary>
        public static string Build => global::Version.GetVersionString(false);

        /// <summary>True on a server (dedicated, or a player hosting) with a world loaded.</summary>
        public static bool ServerReady =>
            ZNet.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null && ZoneSystem.instance != null;

        /// <summary>The emote names this game build has, lower-cased.</summary>
        public static HashSet<string> EmoteNames()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in Enum.GetNames(typeof(Emotes)))
                names.Add(name.ToLowerInvariant());
            return names;
        }

        /// <summary>Every player character in the world: remote players, and a hosting player.</summary>
        public static List<(PlayerSnapshot Snapshot, ZDO Zdo)> Players()
        {
            var result = new List<(PlayerSnapshot, ZDO)>();
            foreach (var peer in ZNet.instance.GetPeers())
                Add(result, peer.m_characterID);
            if (!ZNet.instance.IsDedicated() && Player.m_localPlayer != null)
                Add(result, Player.m_localPlayer.GetZDOID());
            return result;
        }

        /// <summary>
        /// True while a boss fight is on AND the world blocks portals during one,
        /// the same test TeleportWorld.Teleport makes (activeBosses above zero).
        /// </summary>
        public static bool BossFightBlocksPortals()
        {
            var zs = ZoneSystem.instance;
            if (!zs.GetGlobalKey(Key("NoBossPortals"))) return false;
            return zs.GetGlobalKey(Key("activeBosses"), out float active) && active > 0f;
        }

        public static void Teleport(ZDO player, Vec3 to) =>
            ZRoutedRpc.instance.InvokeRoutedRPC(player.GetOwner(), player.m_uid, "RPC_TeleportTo",
                new Vector3(to.X, to.Y, to.Z), Quaternion.identity, true);

        public static void Tell(ZDO player, string text) =>
            ZRoutedRpc.instance.InvokeRoutedRPC(player.GetOwner(), player.m_uid, "Message",
                CenterMessage, text, 0);

        private static void Add(List<(PlayerSnapshot, ZDO)> into, ZDOID id)
        {
            if (id.IsNone()) return;
            var zdo = ZDOMan.instance.GetZDO(id);
            if (zdo == null) return;
            var pos = zdo.GetPosition();
            into.Add((new PlayerSnapshot(
                zdo.GetLong(ZDOVars.s_playerID),
                zdo.GetString(ZDOVars.s_playerName),
                id.ToString(),
                zdo.GetBool(ZDOVars.s_dead),
                zdo.GetInt(ZDOVars.s_emoteID),
                zdo.GetString(ZDOVars.s_emote),
                new Vec3(pos.x, pos.y, pos.z)), zdo));
        }

        // By name at runtime, never as a compiled constant: an update that
        // renumbers GlobalKeys cannot shift these.
        private static GlobalKeys Key(string name) => (GlobalKeys)Enum.Parse(typeof(GlobalKeys), name);
    }
}
