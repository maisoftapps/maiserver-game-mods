using System;
using System.Collections.Generic;
using System.Reflection;

namespace MaiServer.Valheim.WorldSettings
{
    /// <summary>
    /// Everything this mod touches in the game, in one place, so a game update that
    /// moves something fails here, at startup, with the member's name in the
    /// disabled: line, and not somewhere mid-session.
    ///
    /// Why not the public ZoneSystem.SetGlobalKey / RemoveGlobalKey: in Valheim
    /// 1.0 both route through RPC_SetGlobalKey / RPC_RemoveGlobalKey, which call
    /// GlobalKeyAdd / GlobalKeyRemove with canSaveToServerOptionKeys = true. For a
    /// world modifier that also rewrites World.m_startingGlobalKeys, which the
    /// game saves into the world's .fwl file. A mod using the public API would
    /// permanently rewrite the world's own settings, keep them after being
    /// uninstalled, and never be able to put a setting back to "the world's own
    /// value", because it would have overwritten it.
    ///
    /// The game's own boot path (ZoneSystem.SetStartingGlobalKeys) calls the same
    /// two methods with false and then SendGlobalKeys(0). This does exactly that.
    /// The live key set is never written to disk for world modifiers either: the
    /// .db save (ZoneSystem.Save) drops every key below NonServerOption. So an
    /// override lives only in memory, is re-applied by this mod at each boot, and
    /// is gone the moment the mod is.
    /// </summary>
    internal sealed class GameBridge
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly MethodInfo _add;
        private readonly MethodInfo _remove;
        private readonly MethodInfo _send;

        private GameBridge(MethodInfo add, MethodInfo remove, MethodInfo send)
        {
            _add = add;
            _remove = remove;
            _send = send;
        }

        public static GameBridge Bind()
        {
            var zs = typeof(ZoneSystem);
            return new GameBridge(
                Method(zs, "GlobalKeyAdd", typeof(string), typeof(bool)),
                Method(zs, "GlobalKeyRemove", typeof(string), typeof(bool)),
                Method(zs, "SendGlobalKeys", typeof(long)));
        }

        /// <summary>The build as the game reports it, e.g. "l-1.0.15".</summary>
        public static string Build => global::Version.GetVersionString(false);

        /// <summary>
        /// The world modifiers the running game has: every GlobalKeys member below
        /// NonServerOption, less Preset. Read by name at runtime, never as compiled
        /// constants, so a game update that renumbers the enum cannot shift them.
        /// </summary>
        public static List<string> WorldModifierKeys()
        {
            var limit = Convert.ToInt32(Enum.Parse(typeof(GlobalKeys), "NonServerOption"));
            var keys = new List<string>();
            foreach (var value in Enum.GetValues(typeof(GlobalKeys)))
            {
                var name = value.ToString()!;
                if (Convert.ToInt32(value) < limit && name != "Preset")
                    keys.Add(name.ToLowerInvariant());
            }
            return keys;
        }

        /// <summary>True on a server (dedicated, or a player hosting) with a world loaded.</summary>
        public static bool ServerReady =>
            ZNet.instance != null && ZNet.instance.IsServer() && ZoneSystem.instance != null && ZNet.World != null;

        public static object? CurrentWorld => ZNet.World;

        /// <summary>The world's own modifiers, as saved in its .fwl.</summary>
        public static IEnumerable<string> WorldKeys => ZNet.World.m_startingGlobalKeys;

        /// <summary>The live key set, key to value ("" for a flag).</summary>
        public static IReadOnlyDictionary<string, string> LiveKeys => ZoneSystem.instance.m_globalKeysValues;

        public void Add(string line) => _add.Invoke(ZoneSystem.instance, new object[] { line, false });

        public void Remove(string key) => _remove.Invoke(ZoneSystem.instance, new object[] { key, false });

        /// <summary>Pushes the whole key set to every connected player. 0 is ZRoutedRpc.Everybody.</summary>
        public void SendToEveryone() => _send.Invoke(ZoneSystem.instance, new object[] { 0L });

        private static MethodInfo Method(Type type, string name, params Type[] args) =>
            type.GetMethod(name, Instance, null, args, null)
            ?? throw new MissingMethodException($"{type.Name}.{name}({string.Join(", ", Array.ConvertAll(args, a => a.Name))}) not found in this game build");
    }
}
