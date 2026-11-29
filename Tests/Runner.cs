using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace HideoutExtensions.Tests
{
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class TestAttribute : Attribute { }

    internal sealed class TestFailure : Exception { public TestFailure(string message) : base(message) { } }

    internal static class Assert
    {
        public static void True(bool condition, string what) { if (!condition) throw new TestFailure(what); }
        public static void False(bool condition, string what) => True(!condition, what);
        public static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new TestFailure($"{what}: expected {expected}, got {actual}");
        }
        public static void Near(float expected, float actual, float within, string what)
        {
            if (Math.Abs(expected - actual) > within) throw new TestFailure($"{what}: expected {expected} (±{within}), got {actual}");
        }
        public static void Null(object value, string what) { if (value != null) throw new TestFailure($"{what}: expected nothing, got {value}"); }
        public static void NotNull(object value, string what) { if (value == null) throw new TestFailure($"{what}: expected something, got nothing"); }
    }

    /// <summary>Runs every [Test] method (or those whose name contains an argument) and says what passed and failed.</summary>
    internal static class Runner
    {
        private static string Spt => Environment.GetEnvironmentVariable("SPT_PATH") ?? @"F:\SPT";

        private static int Main(string[] args)
        {
            // The game's assemblies aren't copied next to the tests: they're loaded from the SPT folder.
            string[] folders =
            {
                Path.Combine(Spt, "EscapeFromTarkov_Data", "Managed"), Path.Combine(Spt, "BepInEx", "core"), Path.Combine(Spt, "BepInEx", "plugins", "spt"),
            };
            AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
            {
                string file = new AssemblyName(e.Name).Name + ".dll";
                return folders.Select(f => Path.Combine(f, file)).Where(File.Exists).Select(Assembly.LoadFrom).FirstOrDefault();
            };
            return Run(args);
        }

        // Kept apart from Main so nothing of the game's is loaded before the resolver is in.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Run(string[] args)
        {
            Setup.Init();
            var tests = typeof(Runner).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                .Where(m => m.GetCustomAttribute<TestAttribute>() != null)
                .Where(m => args.Length == 0 || args.Any(a => Name(m).IndexOf(a, StringComparison.OrdinalIgnoreCase) >= 0))
                .OrderBy(Name).ToList();
            int failed = 0;
            foreach (MethodInfo test in tests)
            {
                try
                {
                    Setup.Reset();
                    test.Invoke(null, null);
                    Console.WriteLine("  pass  " + Name(test));
                }
                catch (TargetInvocationException e)
                {
                    failed++;
                    Exception inner = e.InnerException;
                    Console.WriteLine("  FAIL  " + Name(test) + ": " + (inner is TestFailure ? inner.Message : inner.ToString()));
                }
            }
            Console.WriteLine($"{tests.Count - failed} of {tests.Count} passed.");
            return failed == 0 ? 0 : 1;
        }

        private static string Name(MethodInfo m) => m.DeclaringType.Name + "." + m.Name;
    }
}
