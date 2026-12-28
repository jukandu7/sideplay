using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Markup;

[assembly: AssemblyTitle("Sideplay")]
[assembly: AssemblyDescription("Bluetooth audio receiver")]
[assembly: AssemblyVersion("1.0.15.0")]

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
        static void Main(string[] args)
        {
            bool startInTray = Array.Exists(args, arg => arg == StartupSetting.TrayArgument);
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset,
                        @"Local\Sideplay.Show.209C7FF8", out bool first))
            {
                if (!first)
                {
                    if (!startInTray) show.Set();
                    return;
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
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.GetBaseException().Message, "Sideplay", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }
    }
}
