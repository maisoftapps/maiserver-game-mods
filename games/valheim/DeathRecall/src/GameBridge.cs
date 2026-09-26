using System;
using System.Collections.Generic;
using System.Reflection;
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
    ///   the area to load and then holds the player at EXACTLY the position given:
    ///   ZoneSystem.FindFloor only confirms there is a floor below, and its height
    ///   is discarded. So the target must be on the ground already: a tombstone or a
    ///   spawn spot, both already at rest. It silently refuses for two
    ///   seconds after a spawn or a portal (m_teleportCooldown), which is why
    ///   Recall only counts a trip once the player arrives. It does NOT check the
    ///   player's inventory, and the server never sees inventories, so the portal
    ///   rule about ore and metal cannot apply here.
    /// - Player.Awake registers "Message" (int type, string text, int amount),
    ///   which shows text on that player's screen.
    /// - A tombstone is a ZDO of the prefab Player.m_tombstone. TombStone.Setup
    ///   writes s_owner (the owner's player id) and TombStone.Awake stamps
    ///   s_timeOfDeath with ZNet.GetTime() ticks the first time. It lives in the
    ///   world save, and the game removes it once it is emptied.
    /// - A bed is any prefab with a Bed component. Claiming one (Bed.Interact ->
    ///   SetOwner) writes s_owner; claiming another does not clear the first. The
    ///   spawn point itself (PlayerProfile.SetCustomSpawnPoint) never leaves the
    ///   player's machine, which is why Recall infers home from evidence.
    /// - A player respawns at Bed.GetSpawnPoint(), the bed's m_spawnPoint child,
    ///   beside it on the floor: that is where a trip home to a bed lands too.
    /// - The world's start is ZoneSystem.GetLocationIcon(Game.m_StartLocation),
    ///   which a server answers from its placed location instances; the game
    ///   spawns a player 2 m above it (Game.FindSpawnPoint).
    /// </summary>
    internal static class GameBridge
    {
        private const int CenterMessage = 2; // MessageHud.MessageType.Center

        private static GlobalKeys _noPortals;
        private static GlobalKeys _noBossPortals;
        private static GlobalKeys _activeBosses;

        // Every object the server holds (ZDOMan loads the whole world), for Scan.
        private static FieldInfo _allZdos = null!;

        /// <summary>
        /// Contract rule 3: find everything at startup, so a game update that renames
        /// something disables the mod at boot, with the name in the log, and never
        /// mid-session. GlobalKeys by name (never compiled constants, so a renumbered
        /// enum cannot shift them); the ZDOVars hashes and ZNetPeer.m_characterID by
        /// touching them here, which resolves them now rather than on the first tick.
        /// </summary>
        public static void Bind()
        {
            _allZdos = typeof(ZDOMan).GetField("m_objectsByID", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingFieldException("ZDOMan.m_objectsByID not found in this game build");
            _noPortals = Key("NoPortals");
            _noBossPortals = Key("NoBossPortals");
            _activeBosses = Key("activeBosses");
            _ = ZDOVars.s_playerID + ZDOVars.s_playerName + ZDOVars.s_dead + ZDOVars.s_emoteID + ZDOVars.s_emote
                + ZDOVars.s_owner + ZDOVars.s_timeOfDeath;
            if (typeof(ZNetPeer).GetField("m_characterID") == null)
                throw new MissingFieldException("ZNetPeer.m_characterID not found in this game build");
            if (typeof(ZDO).GetMethod("GetRotation", Type.EmptyTypes) == null)
                throw new MissingMethodException("ZDO.GetRotation() not found in this game build");
            if (typeof(ZNet).GetMethod("GetWorldUID", Type.EmptyTypes) == null)
                throw new MissingMethodException("ZNet.GetWorldUID() not found in this game build");

            // The two RPCs are handled on the player's own game, which would drop a
            // call with the wrong arguments without a word. Check both handlers here,
            // by the exact arguments this mod sends.
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            if (typeof(Character).GetMethod("RPC_TeleportTo", any, null,
                    new[] { typeof(long), typeof(Vector3), typeof(Quaternion), typeof(bool) }, null) == null)
                throw new MissingMethodException("Character.RPC_TeleportTo(long, Vector3, Quaternion, bool) not found in this game build");
            if (typeof(Player).GetMethod("RPC_Message", any, null,
                    new[] { typeof(long), typeof(int), typeof(string), typeof(int) }, null) == null)
                throw new MissingMethodException("Player.RPC_Message(long, int, string, int) not found in this game build");
        }

        /// <summary>The build as the game reports it, e.g. "l-1.0.15".</summary>
        public static string Build => global::Version.GetVersionString(false);

        /// <summary>True on a server (dedicated, or a player hosting) with a world loaded.</summary>
        public static bool ServerReady =>
            ZNet.instance != null && ZNet.instance.IsServer() && ZDOMan.instance != null && ZoneSystem.instance != null;

        /// <summary>The loaded world, to notice a player host switching worlds.</summary>
        public static object? CurrentWorld => ZNet.World;

        /// <summary>The loaded world's id, which its save keeps: what the ways back are filed under.</summary>
        public static long WorldUid => ZNet.instance.GetWorldUID();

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
        /// Why the world's portal rules forbid a trip right now, or null. The same
        /// tests TeleportWorld.Teleport makes, in its order: NoPortals first, then
        /// NoBossPortals while activeBosses is above zero. (Its other boss test reads
        /// the player's own screen, which the server cannot see.)
        /// </summary>
        public static string? PortalRuleBlocks()
        {
            var zs = ZoneSystem.instance;
            if (zs.GetGlobalKey(_noPortals)) return "Portals are switched off on this world, so this is too.";
            if (zs.GetGlobalKey(_noBossPortals) && zs.GetGlobalKey(_activeBosses, out float active) && active > 0f)
                return "Not while a boss fight is on.";
            return null;
        }

        private static int _tombstoneHash;
        // Bed prefab hash -> where its spawn point sits, in the bed's own space.
        private static Dictionary<int, Vector3> _beds = new Dictionary<int, Vector3>();

        /// <summary>
        /// The prefabs a lookup looks for, read from the game's own prefab list once
        /// the world is loaded (ZNetScene exists only then): the Player prefab's
        /// m_tombstone, and every prefab with a Bed component. Utils.GetPrefabName is
        /// what ZNetView hashes, so a renamed clone still matches.
        /// </summary>
        /// <returns>False when the world is not loaded yet: try again next tick.</returns>
        public static bool PrepareWorld()
        {
            var scene = ZNetScene.instance;
            if (scene == null) return false;
            var player = scene.GetPrefab("Player") ?? throw new MissingMemberException("no Player prefab in this game build");
            var tomb = player.GetComponent<Player>()?.m_tombstone
                ?? throw new MissingFieldException("the Player prefab has no m_tombstone in this game build");
            _tombstoneHash = Utils.GetPrefabName(tomb).GetStableHashCode();
            _beds = new Dictionary<int, Vector3>();
            foreach (var prefab in scene.m_prefabs)
            {
                var bed = prefab != null ? prefab.GetComponent<Bed>() : null;
                if (bed == null) continue;
                var offset = bed.m_spawnPoint != null ? prefab!.transform.InverseTransformPoint(bed.m_spawnPoint.position) : Vector3.zero;
                _beds[Utils.GetPrefabName(prefab!).GetStableHashCode()] = offset;
            }
            if (_beds.Count == 0) throw new MissingMemberException("no bed prefabs in this game build");
            return true;
        }

        public static int BedKinds => _beds.Count;

        /// <summary>
        /// Every tombstone and claimed bed in the world, by owner, in one pass over
        /// every object the server holds (the whole world: ZDOMan loads it all).
        /// </summary>
        public static (Dictionary<long, List<DeathSpot>> Tombstones, Dictionary<long, List<BedSpot>> Beds, int Looked) Scan()
        {
            var tombstones = new Dictionary<long, List<DeathSpot>>();
            var beds = new Dictionary<long, List<BedSpot>>();
            var all = (Dictionary<ZDOID, ZDO>)_allZdos.GetValue(ZDOMan.instance)!;
            foreach (var zdo in all.Values)
            {
                var prefab = zdo.GetPrefab();
                var isTomb = prefab == _tombstoneHash;
                Vector3 spawnOffset = default;
                if (!isTomb && !_beds.TryGetValue(prefab, out spawnOffset)) continue;
                var owner = zdo.GetLong(ZDOVars.s_owner);
                if (owner == 0) continue;
                var pos = zdo.GetPosition();
                if (!isTomb) pos += zdo.GetRotation() * spawnOffset;  // as Bed.GetSpawnPoint()
                var at = new Vec3(pos.x, pos.y, pos.z);
                if (isTomb)
                {
                    if (!tombstones.TryGetValue(owner, out var list)) tombstones[owner] = list = new List<DeathSpot>();
                    list.Add(new DeathSpot(zdo.m_uid.ToString(), at, zdo.GetLong(ZDOVars.s_timeOfDeath)));
                }
                else
                {
                    if (!beds.TryGetValue(owner, out var list)) beds[owner] = list = new List<BedSpot>();
                    list.Add(new BedSpot(zdo.m_uid.ToString(), at));
                }
            }
            return (tombstones, beds, all.Count);
        }

        /// <summary>The world's start, or null if it has none.</summary>
        public static Vec3? WorldStart()
        {
            if (Game.instance == null || !ZoneSystem.instance.GetLocationIcon(Game.instance.m_StartLocation, out var pos)) return null;
            return new Vec3(pos.x, pos.y, pos.z);
        }

        public static void Teleport(ZDO player, Vec3 to) =>
            ZRoutedRpc.instance.InvokeRoutedRPC(player.GetOwner(), player.m_uid, "RPC_TeleportTo",
                new Vector3(to.X, to.Y, to.Z), player.GetRotation(), true);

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
