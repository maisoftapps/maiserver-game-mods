using System;
using System.Collections.Generic;
using System.Globalization;

namespace MaiServer.Valheim.WorldSettings
{
    /// <summary>What a flag setting asks for. WorldDefault leaves the world's own modifier alone.</summary>
    public enum Override
    {
        WorldDefault,
        On,
        Off,
    }

    /// <summary>One global key: absent, or present with a value ("" for a flag).</summary>
    internal readonly struct KeyState : IEquatable<KeyState>
    {
        public static readonly KeyState Absent = default;

        private KeyState(string value)
        {
            Present = true;
            Value = value;
        }

        public bool Present { get; }
        public string Value { get; }

        public static KeyState Of(string value) => new KeyState(value ?? "");

        /// <summary>
        /// Values compare as numbers when both are numbers, so "75" and "75.0" are
        /// the same setting. The game writes them with float.ToString, which is
        /// not guaranteed to match how a person or a host wrote them.
        /// </summary>
        public bool Equals(KeyState other)
        {
            if (Present != other.Present) return false;
            if (!Present) return true;
            if (TryNumber(Value, out var a) && TryNumber(other.Value, out var b))
                return Math.Abs(a - b) < 0.0001;
            return string.Equals(Value, other.Value, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object? obj) => obj is KeyState k && Equals(k);
        public override int GetHashCode() => Present ? 1 : 0;

        private static bool TryNumber(string s, out double d) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }

    internal sealed class KeyChange
    {
        public KeyChange(SettingSpec spec, KeyState target, bool restoringWorld)
        {
            Spec = spec;
            Target = target;
            RestoringWorld = restoringWorld;
        }

        public SettingSpec Spec { get; }
        public KeyState Target { get; }
        /// <summary>True when the setting went back to WorldDefault and this puts the world's value back.</summary>
        public bool RestoringWorld { get; }

        /// <summary>
        /// The line the game stores: "nobuildcost", "enemydamage 50". Only a key
        /// being set has one; an absent key has no value at all.
        /// </summary>
        public string Line => Target.Present
            ? (Target.Value.Length == 0 ? Spec.Key : Spec.Key + " " + Target.Value)
            : throw new InvalidOperationException($"{Spec.Key} is being removed, so it has no line");

        /// <summary>
        /// What ChurnGuard compares, one per distinct outcome. Not <see cref="Line"/>:
        /// removing a flag and setting it would otherwise both read "nobuildcost",
        /// so switching it on and off would look like one value re-applied and get
        /// paused. (BTX 2, 2026-09-25: reading Line for a removal threw after every
        /// switch-off, right after the applied: line.)
        /// </summary>
        public string ChurnToken => Target.Present ? Line : "-" + Spec.Key;

        public string Describe()
        {
            var state = Spec.Kind == SettingKind.Flag
                ? (Target.Present ? "on" : "off")
                : (Target.Present ? Target.Value : "normal");
            return RestoringWorld
                ? $"{Spec.Key} back to the world's own setting ({state})"
                : $"{Spec.Key} {state}";
        }
    }

    internal sealed class Plan
    {
        public Plan(List<KeyChange> changes, HashSet<string> touched)
        {
            Changes = changes;
            Touched = touched;
        }

        public List<KeyChange> Changes { get; }
        /// <summary>Keys this mod is holding away from the world's value. Carry into the next Plan call.</summary>
        public HashSet<string> Touched { get; }
    }

    /// <summary>
    /// Stops this mod fighting something else forever. When another mod or a
    /// script keeps putting a key back, re-applying it every second means a log
    /// line and a key broadcast to every player every second, for good. After
    /// <see cref="Limit"/> re-applies of the SAME value inside <see cref="Window"/>,
    /// the key is paused for <see cref="Pause"/> and the caller says so once.
    /// A new value from the config is not a re-apply, so toggling is never paused.
    /// </summary>
    internal sealed class ChurnGuard
    {
        public const int Limit = 5;
        public static readonly TimeSpan Window = TimeSpan.FromSeconds(60);
        public static readonly TimeSpan Pause = TimeSpan.FromMinutes(5);

        private readonly Dictionary<string, string> _lastLine = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, List<TimeSpan>> _reapplies = new Dictionary<string, List<TimeSpan>>(StringComparer.Ordinal);
        private readonly Dictionary<string, TimeSpan> _pausedUntil = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);

        public bool IsPaused(string key, TimeSpan now) =>
            _pausedUntil.TryGetValue(key, out var until) && now < until;

        /// <summary>Records an apply. True when this one tipped the key into a pause.</summary>
        public bool Record(string key, string line, TimeSpan now)
        {
            var same = _lastLine.TryGetValue(key, out var last) && last == line;
            _lastLine[key] = line;
            if (!same)
            {
                _reapplies.Remove(key);
                return false;
            }

            if (!_reapplies.TryGetValue(key, out var times))
                _reapplies[key] = times = new List<TimeSpan>();
            times.Add(now);
            times.RemoveAll(t => now - t > Window);
            if (times.Count < Limit) return false;

            times.Clear();
            _pausedUntil[key] = now + Pause;
            return true;
        }
    }

    /// <summary>
    /// Works out which global keys to change. Pure: no game types, so it is tested
    /// without the game.
    ///
    /// The rule: a setting that is not WorldDefault is enforced every time,
    /// because the game itself re-applies the world's own keys at boot. A setting
    /// that goes back to WorldDefault gets the world's value restored once, and is
    /// then left alone for good. A setting that was always WorldDefault is never
    /// touched, even if its live value differs from the world's: something else
    /// (an admin command, another mod) put it there, and contract rule 2 says
    /// installing this mod changes nothing.
    /// </summary>
    internal static class Reconciler
    {
        public static Plan Plan(
            IEnumerable<SettingSpec> specs,
            IReadOnlyDictionary<string, KeyState?> wanted,
            IReadOnlyDictionary<string, string> world,
            IReadOnlyDictionary<string, string> live,
            IReadOnlyCollection<string> touched)
        {
            var changes = new List<KeyChange>();
            var nowTouched = new HashSet<string>(StringComparer.Ordinal);

            foreach (var spec in specs)
            {
                KeyState target;
                bool restoring;

                if (wanted.TryGetValue(spec.Key, out var want) && want.HasValue)
                {
                    target = want.Value;
                    restoring = false;
                    nowTouched.Add(spec.Key);
                }
                else if (Contains(touched, spec.Key))
                {
                    target = StateOf(world, spec.Key);
                    restoring = true;
                }
                else
                {
                    continue;
                }

                if (!StateOf(live, spec.Key).Equals(target))
                    changes.Add(new KeyChange(spec, target, restoring));
            }

            return new Plan(changes, nowTouched);
        }

        /// <summary>What a config value asks for, or null for WorldDefault.</summary>
        public static KeyState? Wanted(SettingSpec spec, object configValue)
        {
            if (spec.Kind == SettingKind.Flag)
            {
                return (Override)configValue switch
                {
                    Override.On => KeyState.Of(""),
                    Override.Off => KeyState.Absent,
                    _ => null,
                };
            }

            var n = (int)configValue;
            if (n < 0) return null; // Settings.WorldDefault, or anything below it
            if (n < spec.Min) n = spec.Min;
            if (n > spec.Max) n = spec.Max;
            return KeyState.Of(n.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Parses the world's starting keys ("enemydamage 75", "nobuildcost") the way
        /// the game does: the key is everything before the first space, lower-cased.
        /// </summary>
        public static Dictionary<string, string> ParseLines(IEnumerable<string> lines)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var raw in lines)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var line = raw.Trim().ToLowerInvariant();
                var space = line.IndexOf(' ');
                if (space < 0) result[line] = "";
                else result[line.Substring(0, space)] = line.Substring(space + 1).Trim();
            }
            return result;
        }

        private static KeyState StateOf(IReadOnlyDictionary<string, string> keys, string key) =>
            keys.TryGetValue(key, out var value) ? KeyState.Of(value) : KeyState.Absent;

        private static bool Contains(IReadOnlyCollection<string> set, string key)
        {
            if (set is HashSet<string> hs) return hs.Contains(key);
            foreach (var k in set) if (k == key) return true;
            return false;
        }
    }
}
