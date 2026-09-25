using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BepInEx.Configuration;

namespace MaiServer.Mods.Common
{
    /// <summary>
    /// Contract rule 4: a change to the config file applies without a restart.
    ///
    /// BepInEx reads its config once at startup and never again. This watches the
    /// file and calls <see cref="ConfigFile.Reload"/> on the game's main thread,
    /// so every entry's SettingChanged fires exactly as if the value had been set
    /// in code. Two ways to notice a change, because either alone is unreliable
    /// on some hosts: a FileSystemWatcher (instant where it works) and a
    /// modification-time poll (works everywhere, including network and container
    /// volumes where inotify events never arrive).
    ///
    /// Call <see cref="Tick"/> from the plugin's Update. Nothing here touches the
    /// game; the watcher thread only raises a flag.
    /// </summary>
    internal sealed class LiveConfig : IDisposable
    {
        // A writer that replaces a file in several steps would be read half-written
        // without this: reload only once the file has been quiet this long.
        private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);
        private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(2);

        private readonly ConfigFile _config;
        private readonly ModLog _log;
        private readonly FileSystemWatcher? _watcher;
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        // Both set from the watcher thread, read on the main thread.
        private int _changed;
        private long _lastChangeTicks;
        private TimeSpan _nextPoll;
        private DateTime _lastWrite;

        public LiveConfig(ConfigFile config, ModLog log)
        {
            _config = config;
            _log = log;
            _lastWrite = LastWrite();

            var path = config.ConfigFilePath;
            try
            {
                _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                };
                _watcher.Changed += (_, _) => MarkChanged();
                _watcher.Created += (_, _) => MarkChanged();
                _watcher.Renamed += (_, _) => MarkChanged();
                _watcher.EnableRaisingEvents = true;
            }
            catch (Exception e)
            {
                _watcher = null;
                _log.Info($"file watcher unavailable ({e.GetType().Name}), using the poll alone");
            }
        }

        /// <summary>Raised on the main thread after a reload, once per settled change.</summary>
        public event Action? Reloaded;

        /// <summary>Call every frame. Cheap: at most one stat() every two seconds.</summary>
        public void Tick()
        {
            var now = _clock.Elapsed;

            if (now >= _nextPoll)
            {
                _nextPoll = now + PollEvery;
                var write = LastWrite();
                if (write != _lastWrite)
                {
                    _lastWrite = write;
                    MarkChanged();
                }
            }

            if (Volatile.Read(ref _changed) == 0) return;
            if (now - TimeSpan.FromTicks(Interlocked.Read(ref _lastChangeTicks)) < Settle) return;

            Interlocked.Exchange(ref _changed, 0);
            // A change that landed between the check above and clearing the flag
            // means the writer is still going: put the flag back and wait.
            if (_clock.Elapsed - TimeSpan.FromTicks(Interlocked.Read(ref _lastChangeTicks)) < Settle)
            {
                Interlocked.Exchange(ref _changed, 1);
                return;
            }

            // A host that deletes and rewrites the file can be caught in between.
            // The next write raises another change, so skipping is safe.
            if (!File.Exists(_config.ConfigFilePath)) return;

            _lastWrite = LastWrite();

            // BepInEx saves the whole file every time a reload changes an entry
            // (SaveOnConfigSet). Mid-reload that would write this mod's half-updated
            // view over the host's file, possibly while the host is still writing it.
            // A reload only ever reads.
            var saveOnSet = _config.SaveOnConfigSet;
            _config.SaveOnConfigSet = false;
            try { _config.Reload(); }
            finally { _config.SaveOnConfigSet = saveOnSet; }

            Reloaded?.Invoke();
        }

        public void Dispose() => _watcher?.Dispose();

        private void MarkChanged()
        {
            Interlocked.Exchange(ref _lastChangeTicks, _clock.Elapsed.Ticks);
            Interlocked.Exchange(ref _changed, 1);
        }

        private DateTime LastWrite()
        {
            try { return File.GetLastWriteTimeUtc(_config.ConfigFilePath); }
            // Anything at all (permissions, a vanished mount): treat it as "no file"
            // and let the next poll try again, rather than failing the tick.
            catch (Exception) { return DateTime.MinValue; }
        }
    }
}
