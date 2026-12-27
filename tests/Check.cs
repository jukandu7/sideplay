using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Sideplay
{
    internal static class Check
    {
        [STAThread]
        static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            PanelController trayPanel = null;
            app.Startup += async (s, e) =>
            {
                try
                {
                    CheckStartup();
                    await ReceiverTests.Run();
                    await Inspect();
                    // Match Program.Main: the tray controller outlives the WPF event loop.
                    var window = Program.LoadWindow();
                    window.ShowActivated = false;
                    window.ShowInTaskbar = false;
                    window.Opacity = 0;
                    app.MainWindow = window;
                    app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                    trayPanel = new PanelController(window);
                    bool closed = false;
                    window.Closed += (sender, args) => closed = true;
                    window.Show();
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    window.Close();
                    if (window.IsVisible || closed)
                        throw new Exception("X should hide the window without closing it.");
                    trayPanel.Exit();
                    if (!closed)
                        throw new Exception("Exit Sideplay did not close the hidden window.");
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
            };
            int result = app.Run();
            try
            {
                trayPanel?.Dispose();
                if (result == 0) Console.WriteLine("Tray exit and cleanup after WPF shutdown passed.");
                return result;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        static void CheckStartup()
        {
            // Exercise the checkbox against a disposable key outside Windows startup settings.
            string testKey = @"Software\SideplayTest-" + Guid.NewGuid().ToString("N");
            const string path = @"C:\Sample Apps\Sideplay.exe";
            var startup = new StartupSetting(testKey, path);
            try
            {
                var window = Program.LoadWindow();
                using (var panel = new PanelController(window, false, startupSetting: startup))
                {
                    var toggle = (CheckBox)window.FindName("StartWithWindows");
                    if (toggle.IsChecked != false) throw new Exception("Startup should default to off.");
                    toggle.IsChecked = true;
                    toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey))
                    {
                        if ((string)key?.GetValue("Sideplay") != "\"" + path + "\" --tray")
                            throw new Exception("Incorrect tray startup command.");
                    }
                    panel.Exit();
                }

                var secondWindow = Program.LoadWindow();
                using (var panel = new PanelController(secondWindow, false, startupSetting: new StartupSetting(testKey, path)))
                {
                    var toggle = (CheckBox)secondWindow.FindName("StartWithWindows");
                    if (toggle.IsChecked != true) throw new Exception("Startup preference did not persist.");
                    toggle.IsChecked = false;
                    toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    if (startup.Enabled) throw new Exception("Startup entry was not removed.");
                    panel.Exit();
                }
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(testKey, false); }
            Console.WriteLine("Startup checkbox, quoted path, persistence and opt-out passed.");
        }

        static async Task Inspect()
        {
            var window = Program.LoadWindow();
            using (var panel = new PanelController(window, false))
            {
                await panel.Scan();
                await panel.UpdateOutput();
                var phones = (ComboBox)window.FindName("Phones");
                Console.WriteLine($"Playback sources: {phones.Items.Count}");
                Console.WriteLine("Selected: " + (phones.SelectedItem as PlaybackSource)?.Name);
                Console.WriteLine("Windows output: " + ((TextBlock)window.FindName("Output")).Text);
                Console.WriteLine("Status: " + ((TextBlock)window.FindName("Status")).Text);
                if (((Button)window.FindName("Action")).IsEnabled != (phones.Items.Count > 0))
                    throw new Exception("Unexpected Connect button state.");
                var body = (FrameworkElement)window.Content;
                body.Measure(new Size(480, double.PositiveInfinity));
                int height = (int)Math.Ceiling(body.DesiredSize.Height);
                body.Arrange(new Rect(0, 0, 480, height));
                body.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);
                var bitmap = new RenderTargetBitmap(480, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(body);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(@"obj\preview.png")) encoder.Save(file);
            }
        }
    }
}
