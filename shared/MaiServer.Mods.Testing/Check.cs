using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace MaiServer.Mods.Testing
{
    /// <summary>
    /// A test runner small enough to read in a minute, so a mod's tests need no
    /// package and run offline. Each test is a named Action; a failed Check throws.
    /// The process exit code is the number of failed tests.
    /// </summary>
    internal static class Check
    {
        public static int Run(params (string Name, Action Body)[] tests)
        {
            var failed = new List<string>();
            foreach (var (name, body) in tests)
            {
                try
                {
                    body();
                    Console.WriteLine($"  ok    {name}");
                }
                catch (Exception e)
                {
                    failed.Add(name);
                    Console.WriteLine($"  FAIL  {name}\n        {e.Message}");
                }
            }
            Console.WriteLine(failed.Count == 0
                ? $"{tests.Length} passed"
                : $"{failed.Count} of {tests.Length} failed: {string.Join(", ", failed)}");
            return failed.Count;
        }

        public static void That(bool condition, string message = "",
            [CallerArgumentExpression(nameof(condition))] string expression = "")
        {
            if (!condition) throw new Exception($"expected {expression}{(message.Length > 0 ? ": " + message : "")}");
        }

        public static void Equal<T>(T expected, T actual,
            [CallerArgumentExpression(nameof(actual))] string expression = "")
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception($"{expression}: expected <{expected}>, got <{actual}>");
        }
    }
}
