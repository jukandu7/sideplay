using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Sideplay
{
    // What the setup file asks of Sideplay. Both commands run without a window.
    internal static class Installed
    {
        internal const string CloseArgument = "--close", UninstallArgument = "--uninstall";
        internal const string ExitName = @"Local\Sideplay.Exit.209C7FF8";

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

        // Leaves nothing of Sideplay behind but the program file, which the uninstaller deletes.
        internal static int Uninstall(string showName)
        {
            if (!Close(showName, ExitName, TimeSpan.FromSeconds(12))) return 1;
            bool clean = Try(() =>
            {
                if (!Task.Run(CallSetup.RemoveAll).Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
            });
            clean &= Clean(new StartupSetting(), LastSession.DefaultKey, Path.GetDirectoryName(CallLog.Default));
            return clean ? 0 : 1;
        }

        // Another copy's startup entry stays, because it belongs to that copy.
        internal static bool Clean(StartupSetting startup, string settings, string logs) =>
            Try(() => { if (startup.Enabled) startup.Enabled = false; }) &
            Try(() => Registry.CurrentUser.DeleteSubKeyTree(settings, false)) &
            Try(() => { if (Directory.Exists(logs)) Directory.Delete(logs, true); });

        private static bool Try(Action act)
        {
            try { act(); return true; }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Clean-up step failed: " + ex.Message); return false; }
        }
    }
}
