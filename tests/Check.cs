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
                    CheckWave();
                    CheckStartup();
                    CheckReconnectPreference();
                    await ReceiverTests.Run();
                    await CallTests.Run();
                    await LinkTests.Run();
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

        static void CheckWave()
        {
            const string source = @"BTHENUM\MediaSource";
            const string input = @"SWD\MMDEVAPI\endpoint";
            if (PhoneMeter.MatchEndpoint(source, @"bthenum\mediasource", input) != "endpoint" ||
                PhoneMeter.MatchEndpoint(source, @"BTHHFENUM\Calls", input) != null ||
                PhoneMeter.MatchEndpoint(source, @"BTHENUM\AnotherPhone", input) != null ||
                PhoneMeter.MatchEndpoint(null, null, input) != null)
                throw new Exception("The phone meter must match only the selected media source.");

            const int mid = WaveHistory.Count / 2;
            var quiet = new WaveHistory();
            var loud = new WaveHistory();
            if (quiet.Push(0)) throw new Exception("Silence should not redraw the wave.");
            quiet.Push(.01f);
            loud.Push(.6f);
            double onset = loud.Height(mid);
            if (onset <= quiet.Height(mid) || onset <= loud.Height(mid - 1))
                throw new Exception("The center should respond to volume on the first reading.");
            loud.Push(0);
            if (loud.Height(mid) >= onset || loud.Height(mid + 1) <= loud.Height(mid) ||
                loud.Height(mid - 1) != loud.Height(mid + 1))
                throw new Exception("A peak should spread outward in both directions.");
            for (int i = 0; i < mid; i++) loud.Push(0);
            if (loud.Push(0) || loud.Height(mid) != new WaveHistory().Height(mid))
                throw new Exception("Wave did not settle after one pass.");
            for (int i = 0; i <= mid; i++) loud.Push(1);
            // A constant signal used to become one motionless oval.
            for (int frame = 0; frame < 180; frame++)
            {
                loud.Push(1);
                double time = frame / 60.0;
                int crests = 0;
                double movement = 0;
                for (int i = 1; i < WaveHistory.Count - 1; i++)
                {
                    double h = loud.Height(i, time);
                    if (h > 5 && h > loud.Height(i - 1, time) && h >= loud.Height(i + 1, time))
                        crests++;
                    movement += Math.Abs(h - loud.Height(i, time + .2));
                }
                if (crests < 3 || movement < 20)
                    throw new Exception("Steady audio should keep distinct moving peaks.");
                if (loud.Draw(time).Bounds.Height > 30.01)
                    throw new Exception("Wave exceeds the compact height limit.");
            }
            if (quiet.Draw(0).Bounds != quiet.Draw(1).Bounds)
                throw new Exception("An isolated beat should not depend on the ripple phase.");
            if (new WaveHistory().Height(mid, 1) != new WaveHistory().Height(mid, 2))
                throw new Exception("Silence should stay still.");
            Console.WriteLine("Phone isolation, beat response, steady-volume ripples and silence passed.");
        }

        static void CheckReconnectPreference()
        {
            string testKey = @"Software\SideplayTest-" + Guid.NewGuid().ToString("N");
            try
            {
                // Three independent launches with the same per-user preference.
                bool expected = false;
                foreach (bool? change in new bool?[] { true, false, null })
                {
                    var window = Program.LoadWindow();
                    var receiver = new Receiver(a => a(), id => throw new Exception("Unexpected connection"));
                    using (var panel = new PanelController(window, false, receiver, preferencesKey: testKey))
                    {
                        var retry = (CheckBox)window.FindName("Retry");
                        if (retry.IsChecked != expected || receiver.Reconnect != expected || receiver.Busy)
                            throw new Exception("Reconnect was not restored correctly on launch.");
                        if (change.HasValue)
                        {
                            expected = change.Value;
                            retry.IsChecked = change.Value;
                            retry.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(testKey))
                            {
                                if (receiver.Reconnect != change.Value ||
                                    !Equals(key?.GetValue("ReconnectIfDropped"), change.Value ? 1 : 0))
                                    throw new Exception("Reconnect was not saved immediately.");
                            }
                        }
                        panel.Exit();
                    }
                }
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(testKey, false); }
            Console.WriteLine("Reconnect preference persisted on and off across panel restarts.");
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

        // Real Windows call, but each role keeps the microphone it already has.
        static void CheckDefaultMic()
        {
            foreach (int role in DefaultMic.Roles)
            {
                string id = DefaultMic.Read(role);
                if (id == null) continue;
                DefaultMic.Write(id, role);
                if (DefaultMic.Read(role) != id) throw new Exception("The default microphone changed.");
            }
            Console.WriteLine("Windows accepted the current default microphones unchanged.");
        }

        static async Task Inspect()
        {
            var window = Program.LoadWindow();
            using (var panel = new PanelController(window, false))
            {
                await panel.Scan();
                await panel.UpdateOutput();
                // Expand call audio so the preview shows the whole panel.
                ((Button)window.FindName("CallOptions")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var mics = (ComboBox)window.FindName("CallMic");
                for (int i = 0; mics.ItemsSource == null && i < 200; i++) await Task.Delay(10);
                if (mics.ItemsSource == null) throw new Exception("Windows microphones could not be listed.");
                Console.WriteLine($"Microphones: {mics.Items.Count}, default selected: {mics.SelectedItem != null}");
                CheckDefaultMic();
                var phones = (ComboBox)window.FindName("Phones");
                var version = typeof(Program).Assembly.GetName().Version;
                string expected = $"Sideplay v{version.Major}.{version.Minor}.{version.Build}";
                if (version.Revision > 0) expected += "." + version.Revision;
                if (window.Title != expected) throw new Exception("Window title must show the running version.");
                Console.WriteLine("Window title: " + window.Title);
                Console.WriteLine($"Playback sources: {phones.Items.Count}");
                Console.WriteLine("Selected: " + (phones.SelectedItem as PlaybackSource)?.Name);
                // Read-only: finds the matching call device without asking for access.
                foreach (PlaybackSource phone in phones.Items)
                    Console.WriteLine("Call device matches the phone: " + (await CallPhone.Find(phone.Id) != null));
                Console.WriteLine("Call setup: " + new CallSetup().Read() + ", embedded package: " +
                    (typeof(Program).Assembly.GetManifestResourceStream("Calls.msix")?.Length > 0));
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
