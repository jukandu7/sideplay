using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Sideplay
{
    // Windows must close every process that carries the call package before removing it.
    // So Sideplay hands over to a fresh copy outside the package, which removes it and
    // then carries on as the app.
    internal static class CallRemoval
    {
        internal const string Argument = "--remove-calls";
        internal const string Slow = "Windows is taking too long to remove call setup. Music still works. Open Sideplay again later to check.";
        internal const string Blocked = "Couldn’t remove call setup because the old Sideplay didn’t close. Exit Sideplay and try again.";

        // Returns null when the package is gone, or what to tell the user.
        internal static string Finish(Func<TimeSpan, bool> oldClosed, Func<bool> hasIdentity, Func<Task> remove, TimeSpan? limit = null)
        {
            var wait = limit ?? TimeSpan.FromSeconds(12);
            try
            {
                // Removing the package from inside it would freeze this copy too.
                if (hasIdentity() || !oldClosed(wait)) return Blocked;
                return Task.Run(remove).Wait(wait) ? null : Slow;
            }
            catch (Exception ex)
            {
                return $"Couldn’t remove call setup. Music still works. Try again. (0x{ex.GetBaseException().HResult:X8})";
            }
        }

        internal static string Finish(string[] args) =>
            Finish(limit => Closed(int.Parse(args[1]), limit), CallSetup.HasIdentity, CallSetup.RemoveAll);

        private static bool Closed(int id, TimeSpan limit)
        {
            try { using (var old = Process.GetProcessById(id)) return old.WaitForExit((int)limit.TotalMilliseconds); }
            catch (ArgumentException) { return true; }
        }

        internal static void Start(bool reconnect)
        {
            string program = Assembly.GetExecutingAssembly().Location;
            string line = Argument + " " + Process.GetCurrentProcess().Id + (reconnect ? " --connect" : "");
            try { StartFromDesktop(program, line); }
            catch (Exception ex)
            {
                Debug.WriteLine("Desktop start unavailable: " + ex.Message);
                Process.Start(new ProcessStartInfo(program, line) { UseShellExecute = false })?.Dispose();
            }
        }

        // A child of a packaged process can inherit the package identity. The Windows
        // desktop starts programs without it, the same as a double-click.
        internal static void StartFromDesktop(string program, string arguments)
        {
            object Call(object target, string name, BindingFlags kind, params object[] values) =>
                target.GetType().InvokeMember(name, kind, null, target, values);
            var windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true));
            // The desktop itself (8), as a scriptable object (1).
            var find = new object[] { 0, Type.Missing, 8, 0, 1 };
            var byRef = new ParameterModifier(5) { [0] = true, [1] = true, [3] = true };
            var desktop = windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, windows, find,
                new[] { byRef }, null, null) ?? throw new COMException("No desktop");
            var shell = Call(Call(desktop, "Document", BindingFlags.GetProperty), "Application", BindingFlags.GetProperty);
            Call(shell, "ShellExecute", BindingFlags.InvokeMethod, program, arguments, "", "open", 1);
        }
    }
}
