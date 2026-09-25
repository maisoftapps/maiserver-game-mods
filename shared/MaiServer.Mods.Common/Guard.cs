using System;

namespace MaiServer.Mods.Common
{
    /// <summary>
    /// Contract rule 3: a mod never takes a server down. Every entry point runs
    /// through here. A failure at startup disables the mod at once; a failure
    /// in steady state is logged, and only a repeating one disables it, so one
    /// odd frame does not switch a mod off but a mod failing every tick stops
    /// filling the log.
    /// </summary>
    internal sealed class Guard
    {
        private const int FailuresBeforeDisable = 3;

        private readonly ModLog _log;
        private int _consecutiveFailures;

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

        /// <summary>Runs steady-state work, tolerating the odd failure.</summary>
        public void Try(string what, Action work)
        {
            if (Disabled) return;
            try
            {
                work();
                _consecutiveFailures = 0;
            }
            catch (Exception e)
            {
                _consecutiveFailures++;
                if (_consecutiveFailures >= FailuresBeforeDisable)
                    Disable($"{what} failed {_consecutiveFailures} times in a row: {Describe(e)}");
                else
                    _log.Warn($"{what} failed, will retry: {Describe(e)}");
            }
        }

        public void Disable(string reason)
        {
            if (Disabled) return;
            Disabled = true;
            _log.Disabled(reason);
        }

        private static string Describe(Exception e) => e.GetType().Name + ": " + e.Message;
    }
}
