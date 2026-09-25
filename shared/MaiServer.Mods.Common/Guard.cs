using System;
using System.Collections.Generic;
using System.Reflection;

namespace MaiServer.Mods.Common
{
    /// <summary>
    /// Contract rule 3: a mod never takes a server down. Every entry point runs
    /// through here. A failure at startup disables the mod at once; a failure
    /// in steady state is logged, and only a repeating one disables it, so one
    /// odd frame does not switch a mod off but a mod failing every tick stops
    /// filling the log.
    ///
    /// Failures are counted per entry point. A shared counter would be reset by
    /// whichever entry point succeeds every frame, and the one failing every
    /// second would warn forever without ever disabling.
    /// </summary>
    internal sealed class Guard
    {
        private const int FailuresBeforeDisable = 3;

        private readonly ModLog _log;
        private readonly Dictionary<string, int> _consecutiveFailures = new Dictionary<string, int>(StringComparer.Ordinal);

        public Guard(ModLog log) => _log = log;

        public bool Disabled { get; private set; }

        /// <summary>Runs startup work. Any exception disables the mod for this session.</summary>
        public bool Startup(Action work)
        {
            try
            {
                work();
                return true;
            }
            catch (Exception e)
            {
                Disable(Describe(e));
                return false;
            }
        }

        /// <summary>
        /// Runs steady-state work, tolerating the odd failure of this entry point.
        /// An entry point that runs very often passes a higher threshold, so the
        /// disable still means "failing for seconds", not "one bad moment". One
        /// warning per failing streak, not one per failure.
        /// </summary>
        public void Try(string what, Action work, int failuresBeforeDisable = FailuresBeforeDisable)
        {
            if (Disabled) return;
            try
            {
                work();
                _consecutiveFailures[what] = 0;
            }
            catch (Exception e)
            {
                _consecutiveFailures.TryGetValue(what, out var n);
                _consecutiveFailures[what] = ++n;
                if (n >= failuresBeforeDisable)
                    Disable($"{what} failed {n} times in a row: {Describe(e)}");
                else if (n == 1)
                    _log.Warn($"{what} failed, will retry: {Describe(e)}");
            }
        }

        public void Disable(string reason)
        {
            if (Disabled) return;
            Disabled = true;
            _log.Disabled(reason);
        }

        /// <summary>
        /// Reflection wraps the game's own exception in TargetInvocationException,
        /// whose message says nothing. Report what actually went wrong, and where:
        /// the message alone could be any of a dozen calls.
        /// </summary>
        private static string Describe(Exception e)
        {
            while (e is TargetInvocationException && e.InnerException != null)
                e = e.InnerException;
            var where = StackWhere.Of(e.StackTrace);
            return e.GetType().Name + ": " + e.Message + (where.Length > 0 ? $" (at {where})" : "");
        }
    }
}
