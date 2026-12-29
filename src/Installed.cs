using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Sideplay
{
    // What the setup file asks of Sideplay. These commands run without a window.
    internal static class Installed
    {
        internal const string UninstallArgument = "--uninstall", InstalledArgument = "--installed";
        internal const int StillOpen = 1, Partly = 2;
        internal const string ExitName = @"Local\Sideplay.Exit.209C7FF8";
        // Set while a call plays on this PC, so the setup file can warn before it closes Sideplay.
        internal const string CallName = @"Local\Sideplay.Call.209C7FF8";

        // Asks the running copy to exit and waits for it. False when it still runs.
        // Versions before 1.5.0 don't listen, so the user has to close those.
        internal static bool Close(string showName, string exitName, TimeSpan limit)
        {
            if (EventWaitHandle.TryOpenExisting(exitName, out var exit))
                using (exit) exit.Set();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (Runs(showName))
            {
                if (clock.Elapsed >= limit) return false;
                Thread.Sleep(50);
            }
            return true;
        }

        private static bool Runs(string showName)
        {
            if (!EventWaitHandle.TryOpenExisting(showName, out var show)) return false;
            show.Dispose();
            return true;
        }

        // Start with Windows as chosen in the setup. An entry of a loose copy moves to this one first.
        internal static int SetStartup(StartupSetting startup, string choice) => Try(() =>
        {
            startup.TakeOver();
            if (choice == "on") startup.Enabled = true;
            else if (choice == "off") startup.Enabled = false;
        }) ? 0 : Partly;

        // Removes what belongs to this copy. A loose copy in another folder keeps its call setup,
        // startup entry and settings.
        internal static int Uninstall(string showName)
        {
            if (!Close(showName, ExitName, TimeSpan.FromSeconds(12))) return StillOpen;
            string folder = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
            var startup = new StartupSetting();
            string calls = null, starts = null;
            bool clean = Try(() => calls = CallSetup.PackageFolder()) & Try(() => starts = startup.EntryFolder);
            // Call setup that points to a deleted copy is of no use to anyone.
            if (calls != null && !Shared(folder, calls))
                clean &= Try(() =>
                {
                    if (!Task.Run(CallSetup.RemoveAll).Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
                });
            clean &= Clean(startup, Shared(folder, calls, starts) || !clean ? null : LastSession.DefaultKey, Path.GetDirectoryName(CallLog.Default));
            return clean ? 0 : Partly;
        }

        // True when another copy still uses the settings and the log. A copy without its program is gone.
        internal static bool Shared(string folder, params string[] used) =>
            Array.Exists(used, other => !string.IsNullOrEmpty(other) && !CallSetup.SameFolder(other, folder) &&
                File.Exists(Path.Combine(other, "Sideplay.exe")));

        // Also removes an entry that is turned off in Windows. Another copy's entry stays. Without settings to remove, the log stays too.
        internal static bool Clean(StartupSetting startup, string settings, string logs) =>
            Try(() => startup.Enabled = false) &
            (settings == null ||
             Try(() => Registry.CurrentUser.DeleteSubKeyTree(settings, false)) &
             Try(() => { if (Directory.Exists(logs)) Directory.Delete(logs, true); }));

        private static bool Try(Action act)
        {
            try { act(); return true; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Clean-up step failed: " + ex.Message); return false; }
        }
    }
}
