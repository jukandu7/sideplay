using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;

[assembly: AssemblyTitle("Sideplay")]
[assembly: AssemblyDescription("Bluetooth audio receiver")]
[assembly: AssemblyVersion("1.5.1.0")]

namespace Sideplay
{
    internal static class Program
    {
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        internal static Window LoadWindow()
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var stream = assembly.GetManifestResourceStream("Main.xaml"))
            {
                var window = (Window)XamlReader.Load(stream);
                var version = assembly.GetName().Version;
                window.Title += " v" + version.ToString(version.Revision == 0 ? 3 : 4);
                window.MaxHeight = SystemParameters.WorkArea.Height;
                window.SourceInitialized += (s, e) =>
                {
                    int dark = 1;
                    DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, 20, ref dark, 4);
                };
                return window;
            }
        }

        private const string ShowName = @"Local\Sideplay.Show.209C7FF8";
        private static EventWaitHandle handover;

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int process);

        // Shows the copy that is already running, or that is about to finish a handover.
        internal static bool ShowRunning(string[] args, string name = ShowName)
        {
            if (!EventWaitHandle.TryOpenExisting(name, out var show)) return false;
            using (show)
            {
                AllowSetForegroundWindow(-1);
                if (!Array.Exists(args, arg => arg == StartupSetting.TrayArgument)) show.Set();
            }
            return true;
        }

        // Windows starts the package entry for every call. Sideplay's own starts carry an argument.
        internal static bool StartedByCall(string[] args, bool identity) =>
            identity && !Array.Exists(args, arg => arg == CallSetup.PackagedArgument || arg == CallRemoval.Argument || arg == CallSetup.InstallArgument);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string StartKind()
        {
            try { return Windows.ApplicationModel.AppInstance.GetActivatedEventArgs()?.Kind.ToString() ?? "unknown"; }
            catch (Exception ex) { return "unreadable 0x" + ex.HResult.ToString("X8"); }
        }

        // Some Windows updates break or repair calls, so the log names the build.
        internal static string WindowsBuild()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return key.GetValue("CurrentBuild") + "." + key.GetValue("UBR");
            }
            catch (Exception) { return "unknown"; }
        }

        [STAThread]
        static int Main(string[] args)
        {
            // The running copy already handles the call, so the window stays as it is.
            if (StartedByCall(args, CallSetup.HasIdentity()))
            {
                CallLog.Location = CallLog.Default;
                CallLog.Write("started by Windows: " + StartKind());
                return 0;
            }
            if (args.Length == 2 && args[0] == CallSetup.InstallArgument) return CallSetup.InstallElevated(args[1]);
            if (args.Length == 2 && args[0] == Installed.InstalledArgument) return Installed.SetStartup(new StartupSetting(), args[1]);
            if (args.Length == 1 && args[0] == Installed.UninstallArgument) return Installed.Uninstall(ShowName);
            bool removing = args.Length >= 2 && args[0] == CallRemoval.Argument;
            if (!removing && ShowRunning(args)) return 0;
            // Calls need the identity from the package entry. Without it, music works as usual.
            if (!removing && CallSetup.ShouldRelaunch(args, new CallSetup().Read()) && CallSetup.Relaunch(args)) return 0;
            CallLog.Location = CallLog.Default;
            CallLog.Write("start " + Assembly.GetExecutingAssembly().GetName().Version.ToString(3) + ", Windows " + WindowsBuild());
            var next = Run(args, removing, out bool wasConnected);
            CallLog.Write("exit");
            if (next == AfterExit.Reopen) Reopen(wasConnected ? new[] { "--connect" } : new string[0]);
            else if (next == AfterExit.RemoveCalls) RemoveCalls(wasConnected);
            return 0;
        }

        private static void Reopen(string[] args)
        {
            if (CallSetup.Relaunch(args)) return;
            var fallback = string.Join(" ", args) + " " + CallSetup.PackagedArgument;
            Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, fallback) { UseShellExecute = false });
        }

        private static void RemoveCalls(bool reconnect)
        {
            try { CallRemoval.Start(reconnect); }
            catch (Exception ex)
            {
                MessageBox.Show($"Couldn’t remove the call setup. Open Sideplay and try again. (0x{ex.HResult:X8})",
                    "Sideplay", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static AfterExit Run(string[] args, bool removing, out bool wasConnected)
        {
            var next = AfterExit.Nothing;
            wasConnected = false;
            bool startInTray = Array.Exists(args, arg => arg == StartupSetting.TrayArgument);
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset,
                        ShowName, out bool first))
            using (var exit = new EventWaitHandle(false, EventResetMode.AutoReset, Installed.ExitName))
            using (var call = new EventWaitHandle(false, EventResetMode.ManualReset, Installed.CallName))
            {
                if (!first && !removing)
                {
                    if (!startInTray) show.Set();
                    return next;
                }
                try
                {
                    // A launch meanwhile finds the event above and opens this copy when it is ready.
                    string problem = removing ? CallRemoval.Finish(args) : null;
                    var app = new Application();
                    StartTimes.App.Step("before the window");
                    var window = LoadWindow();
                    if (CallSetup.HasIdentity()) TaskbarPin.Attach(window);
                    StartTimes.App.Step("window");
                    bool connectOnce = !startInTray && Array.Exists(args, arg => arg == "--connect");
                    using (var panel = new PanelController(window, connectOnce: connectOnce, callProblem: problem, memory: new LastSession(), phoneFinder: new PhoneFinder(),
                        updates: new Updates(Assembly.GetExecutingAssembly().GetName().Version)))
                    {
                        StartTimes.App.Step("panel");
                        panel.CallHere = here => { if (here) call.Set(); else call.Reset(); };
                        window.Dispatcher.InvokeAsync(() => { if (StartTimes.App.Finish() is string line) CallLog.Write(line); },
                            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                        var registration = ThreadPool.RegisterWaitForSingleObject(show,
                            (state, timeout) => window.Dispatcher.InvokeAsync(panel.Restore), null, -1, false);
                        // The setup file closes Sideplay this way before it replaces the program.
                        var leaving = ThreadPool.RegisterWaitForSingleObject(exit,
                            (state, timeout) => window.Dispatcher.InvokeAsync(panel.Exit), null, -1, true);
                        try
                        {
                            if (startInTray)
                            {
                                app.MainWindow = window;
                                app.Startup += async (s, e) => await panel.Scan();
                                app.Run();
                            }
                            else app.Run(window);
                        }
                        finally { registration.Unregister(null); leaving.Unregister(null); }
                        next = panel.Next;
                        wasConnected = panel.WasConnected;
                        // Stay findable until the next copy has taken over.
                        if (next == AfterExit.RemoveCalls) handover = EventWaitHandle.OpenExisting(ShowName);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.GetBaseException().Message, "Sideplay", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            return next;
        }
    }
}
