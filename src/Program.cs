using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;

[assembly: AssemblyTitle("Sideplay")]
[assembly: AssemblyDescription("Bluetooth audio receiver")]
[assembly: AssemblyVersion("1.4.1.0")]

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

        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length == 2 && args[0] == CallSetup.InstallArgument) return CallSetup.InstallElevated(args[1]);
            // Calls need the identity from the package entry. Without it, music works as usual.
            if (CallSetup.ShouldRelaunch(args, new CallSetup().Read()) && CallSetup.Relaunch(args)) return 0;
            var next = Run(args, out bool wasConnected);
            if (next == AfterExit.Reopen) Reopen(wasConnected ? new[] { "--connect" } : new string[0]);
            else if (next == AfterExit.RemoveCalls) RemoveCalls();
            return 0;
        }

        private static void Reopen(string[] args)
        {
            if (CallSetup.Relaunch(args)) return;
            var fallback = string.Join(" ", args) + " " + CallSetup.PackagedArgument;
            Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, fallback) { UseShellExecute = false });
        }

        // Windows may close this process as soon as the package is gone.
        private static void RemoveCalls()
        {
            try { Task.Run(CallSetup.RemoveAll).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                MessageBox.Show($"Couldn’t remove the call setup. Open Sideplay and try again. (0x{ex.HResult:X8})",
                    "Sideplay", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private static AfterExit Run(string[] args, out bool wasConnected)
        {
            var next = AfterExit.Nothing;
            wasConnected = false;
            bool startInTray = Array.Exists(args, arg => arg == StartupSetting.TrayArgument);
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset,
                        @"Local\Sideplay.Show.209C7FF8", out bool first))
            {
                if (!first)
                {
                    if (!startInTray) show.Set();
                    return next;
                }
                try
                {
                    var app = new Application();
                    var window = LoadWindow();
                    bool connectOnce = !startInTray && Array.Exists(args, arg => arg == "--connect");
                    using (var panel = new PanelController(window, connectOnce: connectOnce))
                    {
                        var registration = ThreadPool.RegisterWaitForSingleObject(show,
                            (state, timeout) => window.Dispatcher.InvokeAsync(panel.Restore), null, -1, false);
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
                        finally { registration.Unregister(null); }
                        next = panel.Next;
                        wasConnected = panel.WasConnected;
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
