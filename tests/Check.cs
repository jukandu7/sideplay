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
                    await MicTests.Run();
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

            var wave = new WaveHistory();
            double time = 0;
            bool Feed(float peak) => wave.Push(peak, time += WaveHistory.Step);
            double Tallest(int from, int to)
            {
                double best = 0;
                for (int i = from; i < to; i++) best = Math.Max(best, wave.Height(i));
                return best;
            }
            string still = wave.Draw().ToString();
            if (wave.Push(0, 0) || wave.Draw(5).ToString() != still) throw new Exception("Silence should stay still.");
            for (int i = 0; i < 60; i++) Feed(.1f);
            Feed(.9f);
            double beat = wave.Height(0);
            if (beat < .7) throw new Exception("A beat should show on its first reading.");
            for (int i = 0; i < 10; i++) Feed(.1f);
            if (wave.Height(10) != beat || Tallest(0, 6) > beat * .6)
                throw new Exception("A beat should travel to the headphones and stand out from quieter sound.");
            // A short sound between two bars must not be lost.
            wave.Push(.9f, time + WaveHistory.Step * .4);
            Feed(.1f);
            if (Tallest(0, 2) < .6) throw new Exception("A short sound was missed.");
            // A constant signal used to become one motionless shape.
            for (int i = 0; i < 200; i++) Feed(.8f);
            double low = 1, high = 0;
            for (int i = 0; i < WaveHistory.Count; i++)
            {
                low = Math.Min(low, wave.Height(i));
                high = Math.Max(high, wave.Height(i));
            }
            if (low < .5 || high > low * 1.3 || wave.Draw(time).ToString() == wave.Draw(time + WaveHistory.Step / 2).ToString())
                throw new Exception("Steady sound should move with only slight variation.");
            for (int i = 0; i < 300; i++)
            {
                Feed(i % 9 == 0 ? 1 : .05f);
                var bounds = wave.Draw(time).Bounds;
                if (bounds.Top < 5 || bounds.Bottom > 59) throw new Exception("Wave exceeds its space.");
            }
            for (int i = 0; i <= WaveHistory.Count; i++) Feed(0);
            if (Feed(0) || Tallest(0, WaveHistory.Count) != 0) throw new Exception("Wave did not settle after one pass.");
            // Loud and quiet parts must differ at any playback volume.
            foreach (float volume in new[] { 1f, .1f })
            {
                wave = new WaveHistory();
                for (int i = 0; i < 100; i++) Feed(volume * (i / 20 % 2 == 0 ? .9f : .15f));
                double loud = 0, quiet = 0;
                for (int i = 2; i < 12; i++) quiet += wave.Height(i);
                for (int i = 22; i < 32; i++) loud += wave.Height(i);
                if (Math.Abs(loud - quiet) < 4) throw new Exception("Quiet and loud parts should look different.");
            }
            RenderWaves();
            // Time lost to a busy PC is skipped, not replayed.
            Feed(.5f);
            time += 60;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Feed(.5f);
            if (clock.ElapsedMilliseconds > 100) throw new Exception("A pause should not replay old bars.");
            Console.WriteLine("Phone isolation, traveling beats, short sounds, steady volume and silence passed.");
        }

        // Pictures of made-up sound, for a person to look at.
        static void RenderWaves()
        {
            var random = new Random(7);
            double Noise() => .7 + .3 * random.NextDouble();
            var sounds = new Func<double, double>[]
            {
                t => Math.Sin(t * 2.1) > -.45 ? .3 * Math.Pow(Math.Abs(Math.Sin(t * 12.5)), 1.5) * Noise() + .004 : .003,
                t => Math.Min(1, .32 * Noise() + .75 * Math.Exp(-9 * (t % .5)) + .3 * Math.Exp(-14 * ((t + .25) % .5))),
                t => .8 * Noise(),
                t => .5,
                t => 0,
            };
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(new SolidColorBrush(Color.FromRgb(26, 32, 46)), null, new Rect(0, 0, 720, sounds.Length * 70));
                var pen = new Pen(new LinearGradientBrush(Color.FromRgb(116, 233, 219), Color.FromRgb(179, 162, 255), 0), 2.4)
                    { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                for (int row = 0; row < sounds.Length; row++)
                {
                    var wave = new WaveHistory();
                    double time = 0;
                    for (int shot = 0; shot < 3; shot++)
                    {
                        for (double end = time + (shot == 0 ? 4 : .2); time < end; time += .015) wave.Push((float)sounds[row](time), time);
                        draw.PushTransform(new TranslateTransform(6 + shot * 240, 3 + row * 70));
                        draw.DrawGeometry(null, pen, wave.Draw(time));
                        draw.Pop();
                    }
                }
            }
            var bitmap = new RenderTargetBitmap(1440, sounds.Length * 140, 192, 192, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(@"obj\waves.png")) encoder.Save(file);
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
