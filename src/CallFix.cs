using System;
using System.Diagnostics;

namespace Sideplay
{
    // Windows updates from December 8, 2026 can stop calls for every app. Updates from December 11 or later fix that.
    internal static class CallFix
    {
        // The update that repairs calls on this build, or null when the build is not affected or unknown.
        internal static string For(string build)
        {
            if (!Version.TryParse(build, out var version)) return null;
            int main = version.Major, revision = version.Minor;
            if (main == 26100 || main == 26200 || main == 26300) return revision >= 10248 && revision < 10253 ? "KB5143899" : null;
            return main == 28000 && revision >= 3779 && revision < 3784 ? "KB5143901" : null;
        }

        // Only a failed connection can come from the update. Other problems keep their own advice.
        internal static bool Explains(string problem) => problem == CallLink.Failed || problem == CallLink.NoConnection;

        internal static string Text(string update) => $"Windows needs an update for calls ({update}). Music still works.";

        // The fix is listed under optional updates.
        internal static void Open()
        {
            foreach (string page in new[] { "ms-settings:windowsupdate-optionalupdates", "ms-settings:windowsupdate" })
                try
                {
                    Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
                    return;
                }
                catch (Exception ex) { Debug.WriteLine("Windows Update did not open: " + ex.Message); }
        }
    }
}
