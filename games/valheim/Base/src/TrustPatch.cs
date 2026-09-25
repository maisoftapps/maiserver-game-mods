using System;
using System.Reflection;
using HarmonyLib;

namespace MaiServer.Valheim.Base
{
    /// <summary>
    /// The one place this mod patches the game: the two moments of a join that
    /// decide on the password (see TrustGate). The game has no setting for "this
    /// player needs none", so there is no other way in.
    ///
    /// Both patches work the same way. For a trusted connection only, the server's
    /// password hash (ZNet.m_serverPassword, a static) reads "" for the length of
    /// that one call, as on a server with no password, and a finalizer puts it
    /// back even if the game throws. Everything is on the main thread, and
    /// nothing else in those calls reads it (l-1.0.16: its readers are SetServer,
    /// OpenServer, a Steam registration coroutine and these two).
    ///
    /// Everything here fails closed: an error means the password is asked for,
    /// and a patch that cannot be applied leaves no patch at all.
    /// </summary>
    internal static class TrustPatch
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static FieldInfo? _password;
        private static TrustGate? _gate;
        private static Action<string>? _info;
        private static Action<string>? _warn;
        private static bool _warned;
        // The hash as it was before this mod blanked it, until put back; for Check.
        private static string? _real;

        /// <summary>Hook the game's join. Throws, leaving nothing patched, if this build does not look as expected.</summary>
        public static void Apply(TrustGate gate, string harmonyId, Action<string> info, Action<string> warn)
        {
            var password = typeof(ZNet).GetField("m_serverPassword", BindingFlags.Static | BindingFlags.NonPublic);
            if (password == null || password.FieldType != typeof(string))
                throw new MissingFieldException("ZNet.m_serverPassword (a static string) not found in this game build");
            var handshake = Method("RPC_ServerHandshake", typeof(string));
            var peerInfo = Method("RPC_PeerInfo", typeof(ZPackage));
            if (typeof(ZRpc).GetMethod("GetSocket", Type.EmptyTypes) == null)
                throw new MissingMethodException("ZRpc.GetSocket() not found in this game build");

            _password = password;
            _info = info;
            _warn = warn;
            var harmony = new Harmony(harmonyId);
            try
            {
                // The reply first: a handshake waiver with no reply patch would tell a
                // player's game to send no password, and the game would then refuse it.
                harmony.Patch(peerInfo,
                    prefix: new HarmonyMethod(typeof(TrustPatch), nameof(PeerInfoPrefix)),
                    finalizer: new HarmonyMethod(typeof(TrustPatch), nameof(Restore)));
                harmony.Patch(handshake,
                    prefix: new HarmonyMethod(typeof(TrustPatch), nameof(HandshakePrefix)),
                    finalizer: new HarmonyMethod(typeof(TrustPatch), nameof(Restore)));
            }
            catch
            {
                harmony.UnpatchSelf();
                throw;
            }
            _gate = gate;
        }

        // private void X(ZRpc rpc, T second): the patches below bind "rpc" by name.
        private static MethodInfo Method(string name, Type second)
        {
            var m = typeof(ZNet).GetMethod(name, Private, null, new[] { typeof(ZRpc), second }, null);
            if (m == null || m.GetParameters()[0].Name != "rpc")
                throw new MissingMethodException($"ZNet.{name}(ZRpc rpc, {second.Name}) not found in this game build");
            return m;
        }

        private static void HandshakePrefix(ZRpc rpc, out string? __state)
        {
            __state = null;
            try
            {
                var gate = _gate;
                if (gate == null || !gate.On || rpc == null) return;
                var password = (string?)_password!.GetValue(null);
                if (string.IsNullOrEmpty(password)) return;
                if (!gate.Handshake(rpc, GameBridge.TrustKeyOf(rpc.GetSocket()), DateTime.UtcNow)) return;
                __state = _real = password;
                _password.SetValue(null, "");
            }
            catch (Exception e)
            {
                Failed(e);
            }
        }

        private static void PeerInfoPrefix(ZRpc rpc, out string? __state)
        {
            __state = null;
            try
            {
                var gate = _gate;
                if (gate == null || rpc == null) return;
                var password = (string?)_password!.GetValue(null);
                if (string.IsNullOrEmpty(password)) return;
                // By the connection waived at its handshake: never its socket again,
                // which another mod may have wrapped by now (see TrustGate).
                var key = gate.PeerInfo(rpc, DateTime.UtcNow);
                if (key == null) return;
                __state = _real = password;
                _password.SetValue(null, "");
                _info?.Invoke("trusted: " + key + " joins without the password");
            }
            catch (Exception e)
            {
                Failed(e);
            }
        }

        private static void Restore(string? __state)
        {
            if (__state == null) return;
            try
            {
                _password!.SetValue(null, __state);
                // Only between a blank and its restore does Check have anything to
                // put back: a player host that goes on to host a world with no
                // password must never get this one's.
                _real = null;
            }
            catch (Exception e) { Failed(e); }
        }

        /// <summary>
        /// Called every second, outside any join: the password must never stay
        /// blank. If a finalizer somehow did not put it back, this does.
        /// </summary>
        public static void Check()
        {
            if (_real == null || _password == null) return;
            if ((string?)_password.GetValue(null) != "") return;
            _password.SetValue(null, _real);
            _warn?.Invoke("the server password was left blank after a trusted join; put back");
        }

        private static void Failed(Exception e)
        {
            if (_warned) return;
            _warned = true;
            _warn?.Invoke($"trusted join check failed, so the password is asked for: {e.GetType().Name}: {RequestBox.OneLine(e.Message)}");
        }
    }
}
