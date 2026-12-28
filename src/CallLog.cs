using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Sideplay
{
    // A short list of call and pairing steps on this PC, for finding faults after a restart.
    // Never holds names, addresses, numbers or sound.
    internal static class CallLog
    {
        internal const int Most = 200;
        // Only the running app sets this. Tests write nothing.
        internal static string Location;
        private static readonly object gate = new object();

        internal static string Default => System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sideplay", "steps.log");

        internal static void Write(string step, Exception problem = null)
        {
            if (Location == null) return;
            string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {step}" + (problem == null ? "" : $" 0x{problem.HResult:X8}");
            try
            {
                lock (gate)
                // A second copy, started by Windows for a call, writes here too.
                using (var other = new Mutex(false, @"Local\Sideplay.Steps.209C7FF8"))
                {
                    try { if (!other.WaitOne(500)) return; }
                    catch (AbandonedMutexException) { }
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Location));
                        var lines = File.Exists(Location) ? File.ReadAllLines(Location) : new string[0];
                        File.WriteAllLines(Location, lines.Skip(Math.Max(0, lines.Length - Most + 1)).Concat(new[] { line }));
                    }
                    finally { other.ReleaseMutex(); }
                }
            }
            catch (Exception) { /* The log never gets in the way. */ }
        }

        // Runs a step and notes how it ended.
        internal static void Run(string step, Action act)
        {
            try { act(); }
            catch (Exception ex) { Write(step + " failed", ex); throw; }
            Write(step + " ok");
        }
    }
}
