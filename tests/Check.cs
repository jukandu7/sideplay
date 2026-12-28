using System;
using System.IO;
using System.Linq;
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
            // Three meter readings for each step of the wave.
            bool Feed(float peak, int steps = 1)
            {
                bool active = false;
                for (int i = 0; i < steps * 3; i++) active = wave.Push(peak, time += WaveHistory.Step / 3);
                return active;
            }
            double Reach()
            {
                double best = 0;
                foreach (var curve in wave.Draw(time))
                    best = Math.Max(best, Math.Max(WaveHistory.Middle - curve.Bounds.Top, curve.Bounds.Bottom - WaveHistory.Middle));
                return best / WaveHistory.Tallest;
            }
            string Look(double at) => string.Join("|", wave.Draw(at).Select(c => c.ToString()));

            if (wave.Push(0, 0) || Look(0) != Look(5) || Reach() > .001) throw new Exception("Silence should be one still, flat line.");
            double travel = WaveHistory.Count * WaveHistory.Step;
            if (travel < 3 || travel > 4) throw new Exception("Sound should take 3 to 4 seconds to cross.");
            Feed(.05f, 60);
            Feed(.9f, 2);
            double beat = Math.Max(wave.Level(0), wave.Level(1));
            if (beat < .6) throw new Exception("A beat should rise at once.");
            Feed(.05f, 10);
            if (Math.Max(wave.Level(10), wave.Level(11)) != beat || wave.Level(0) > beat / 2)
                throw new Exception("A beat should travel to the headphones, then settle.");
            for (int i = 1; i <= WaveHistory.Count; i++)
                if (wave.Level(i - 1) < wave.Level(i) - .151 || wave.Level(i - 1) > wave.Level(i) + .601)
                    throw new Exception("The height should never jump.");
            // Constant loud sound used to fill the whole wave.
            wave = new WaveHistory();
            Feed(.9f, 120);
            double steady = wave.Level(5);
            if (steady < .4 || steady > .67 || Reach() < .45 || Reach() > .72) throw new Exception("Constant loud sound should keep headroom.");
            if (Look(time) == Look(time + .02)) throw new Exception("Sound should glide between steps.");
            // No corners: neighboring slopes stay close even across a hard beat.
            double sharpest = 0;
            var bend = new WaveHistory();
            for (int i = 0; i < 400; i++) bend.Push(i % 40 < 6 ? 1f : .03f, i * .015);
            foreach (var curve in bend.Draw(6))
            {
                var shape = PathGeometry.CreateFromGeometry(curve).Figures[0];
                var points = new[] { shape.StartPoint }.Concat(shape.Segments.SelectMany(p => p is PolyLineSegment l ? l.Points.AsEnumerable() : new[] { ((LineSegment)p).Point })).ToArray();
                for (int i = 2; i < points.Length; i++)
                    sharpest = Math.Max(sharpest, Math.Abs(points[i].Y - 2 * points[i - 1].Y + points[i - 2].Y));
            }
            if (sharpest > 3) throw new Exception("The wave has a sharp corner.");
            // The whole wave answers a beat within a tenth of a second and then settles.
            wave = new WaveHistory();
            Feed(.25f, 120);
            double before = Reach(), swollen = 0;
            for (int i = 0; i < 7; i++) wave.Push(.9f, time += .015);
            swollen = Reach();
            Feed(.25f, 40);
            if (swollen < before * 1.12 || Reach() > swollen) throw new Exception("The wave should breathe with a beat.");
            // Loud and quiet parts must differ at any playback volume.
            foreach (float volume in new[] { 1f, .1f })
            {
                wave = new WaveHistory();
                for (int i = 0; i < 6; i++) Feed(volume * (i % 2 == 0 ? .9f : .12f), 20);
                if (wave.Level(26) < 2 * wave.Level(6) || wave.Level(6) < .01) throw new Exception("Quiet sound should be small but visible.");
            }
            for (int i = 0; i < 300; i++)
            {
                Feed(i % 9 == 0 ? 1 : .05f);
                if (Reach() > 1) throw new Exception("Wave exceeds its space.");
            }
            Feed(0, WaveHistory.Count + 12);
            if (Feed(0) || Look(time) != Look(time + 9) || Reach() > .001) throw new Exception("Wave did not settle into a flat line.");
            RenderWaves();
            // Time lost to a busy PC is skipped, not replayed.
            Feed(.5f);
            time += 60;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Feed(.5f);
            if (clock.ElapsedMilliseconds > 100) throw new Exception("A pause should not replay old sound.");
            Console.WriteLine("Phone isolation, traveling beats, headroom, quiet sound and silence passed.");
        }

        // Frames of made-up sound in order, for a person to look at.
        static void RenderWaves()
        {
            var random = new Random(7);
            double Noise() => .7 + .3 * random.NextDouble();
            // Speech, a beat, constant loud music, a quiet passage and sound that stops.
            var sounds = new Func<double, double>[]
            {
                t => Math.Sin(t * 2.1) > -.45 ? .3 * Math.Pow(Math.Abs(Math.Sin(t * 9)), 1.5) * Noise() + .004 : .003,
                t => Math.Min(1, .3 * Noise() + .75 * Math.Exp(-9 * (t % .5))),
                t => .85 * Noise(),
                t => t < 4.5 ? .7 * Noise() : .05 * Noise(),
                t => t < 6 ? .5 * Noise() : 0,
            };
            const int shots = 5, wide = 240, high = 70;
            var sheet = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(26, 32, 46)) };
            foreach (string name in new[] { "Signal", "MicWave" })
                foreach (var sound in sounds)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Height = high };
                    sheet.Children.Add(row);
                    var history = new WaveHistory();
                    double time = 0;
                    for (int shot = 0; shot < shots; shot++)
                    {
                        for (double end = time + (shot == 0 ? 6 : .4); time < end; time += .015) history.Push((float)sound(time), time);
                        var panel = (Grid)Program.LoadWindow().FindName(name);
                        ((Viewbox)panel.Parent).Child = null;
                        panel.Margin = new Thickness(6, 3, 6, 3);
                        var curves = history.Draw(time);
                        for (int i = 0; i < panel.Children.Count; i++)
                            ((System.Windows.Shapes.Path)panel.Children[i]).Data = curves[Math.Max(0, i - 1)];
                        row.Children.Add(panel);
                    }
                }
            var size = new Size(wide * shots, high * sounds.Length * 2);
            sheet.Measure(size);
            sheet.Arrange(new Rect(size));
            sheet.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)size.Width * 3 / 2, (int)size.Height * 3 / 2, 144, 144, PixelFormats.Pbgra32);
            bitmap.Render(sheet);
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
