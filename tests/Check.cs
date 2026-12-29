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
                    PinTests.Run();
                    await InstallTests.Run();
                    await ReceiverTests.Run();
                    await FinderTests.Run();
                    await CallTests.Run();
                    await LinkTests.Run();
                    await MicTests.Run();
                    await SoundTests.Run();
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

        // Only this phone's hands-free input counts: not its output, its music or another phone.
        private static bool CallInputMatches()
        {
            Guid phone = Guid.NewGuid();
            const string input = @"SWD\MMDEVAPI\{0.0.1.00000000}.{a}", output = @"SWD\MMDEVAPI\{0.0.0.00000000}.{a}", calls = @"BTHHFENUM\Calls";
            return PhoneMeter.MatchCall(phone, phone, calls, input) == "{0.0.1.00000000}.{a}" &&
                PhoneMeter.MatchCall(phone, phone, calls, output) == null &&
                PhoneMeter.MatchCall(phone, phone, @"BTHENUM\Music", input) == null &&
                PhoneMeter.MatchCall(phone, Guid.NewGuid(), calls, input) == null &&
                PhoneMeter.MatchCall(Guid.Empty, Guid.Empty, calls, input) == null &&
                PhoneMeter.MatchCall(phone, phone, null, input) == null;
        }

        static void CheckWave()
        {
            const string source = @"BTHENUM\MediaSource";
            const string input = @"SWD\MMDEVAPI\endpoint";
            if (PhoneMeter.MatchEndpoint(source, @"bthenum\mediasource", input) != "endpoint" ||
                PhoneMeter.MatchEndpoint(source, @"BTHHFENUM\Calls", input) != null ||
                PhoneMeter.MatchEndpoint(source, @"BTHENUM\AnotherPhone", input) != null ||
                PhoneMeter.MatchEndpoint(null, null, input) != null || !CallInputMatches())
                throw new Exception("The phone meter must match only the selected media source.");

            var wave = new WaveHistory();
            double time = 0;
            bool Feed(float peak, double seconds)
            {
                bool active = false;
                for (double end = time + seconds; time < end - .001; ) active = wave.Push(peak, time += .015);
                return active;
            }
            double[] Bars() => Enumerable.Range(0, WaveHistory.Count).Select(wave.Height).ToArray();
            string Look() => wave.Draw().ToString();

            string dots = Look();
            if (Feed(0, 1) || Look() != dots || Bars().Any(h => h != WaveHistory.Dot)) throw new Exception("Silence should be still dots.");
            // One beat enters beside the phone, keeps its height and crosses in 1.8 seconds.
            Feed(1, .15);
            double beat = Bars().Max();
            if (Array.IndexOf(Bars(), beat) > 3 || beat < 20) throw new Exception("A beat should rise at once beside the phone.");
            int start = Array.IndexOf(Bars(), beat);
            Feed(0, .9);
            int moved = Enumerable.Range(0, 40).First(i => wave.Height(i) == beat) - start;
            if (Math.Abs(moved - WaveHistory.Count / 2.0) > 1.5) throw new Exception("A beat should be halfway after 0.9 seconds.");
            string before = Look();
            Feed(0, .015);
            if (Look() == before) throw new Exception("Bars should glide between steps.");
            Feed(0, 3);
            if (Feed(0, .1) || Bars().Any(h => h != WaveHistory.Dot)) throw new Exception("The wave should settle into dots.");
            before = Look();
            Feed(0, 1);
            if (Look() != before) throw new Exception("Settled dots should hold still.");
            // Constant loud sound used to fill every bar.
            Feed(.9f, 12);
            var loud = Bars();
            if (loud.Max() > 45 || loud.Max() < 24 || loud.Min() > loud.Max() * .6 || loud.Distinct().Count() < 20)
                throw new Exception("Constant loud sound should keep headroom and uneven bars.");
            Feed(.03f, 12);
            if (Bars().Average() * 2.5 > loud.Average() || Bars().Max() <= WaveHistory.Dot)
                throw new Exception("Quiet sound should be small but visible.");
            Feed(0, 6);
            for (int i = 0; i < 40; i++)
            {
                Feed(i % 4 == 0 ? 1 : 0, .1);
                if (Bars().Max() > 64) throw new Exception("Wave exceeds its space.");
            }
            RenderWaves();
            // Time lost to a busy PC is skipped, not replayed.
            before = Look();
            time += 60;
            wave.Push(1, time);
            if (time < 60 || Bars().Count(h => h > WaveHistory.Dot) == 0) throw new Exception("A pause should not clear or replay the wave.");
            Console.WriteLine("Phone isolation, traveling bars, headroom, quiet sound and silence passed.");
        }

        // Frames of made-up sound in order, for a person to look at.
        static void RenderWaves()
        {
            var random = new Random(7);
            double Noise() => .7 + .3 * random.NextDouble();
            // Music, voice, constant loud sound, a quiet passage and sound that stops.
            var sounds = new Func<double, double>[]
            {
                t => Math.Min(1, .25 * Noise() + .75 * Math.Exp(-9 * (t % .5)) + .3 * Math.Exp(-14 * ((t + .25) % .5))),
                t => Math.Sin(t * 2.1) > -.45 ? .3 * Math.Pow(Math.Abs(Math.Sin(t * 9)), 1.5) * Noise() + .004 : .003,
                t => .9 * Noise(),
                t => t < 6.6 ? .7 * Noise() : .04 * Noise(),
                t => t < 6.6 ? .5 * Noise() : 0,
            };
            const int shots = 5, wide = 240, high = 70;
            var sheet = new StackPanel { Background = new SolidColorBrush(Color.FromRgb(26, 32, 46)) };
            foreach (var sound in sounds)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Height = high };
                sheet.Children.Add(row);
                var history = new WaveHistory();
                double time = 0;
                for (int shot = 0; shot < shots; shot++)
                {
                    for (double end = time + (shot == 0 ? 6 : .7); time < end; time += .015) history.Push((float)sound(time), time);
                    var path = (System.Windows.Shapes.Path)Program.LoadWindow().FindName("Signal");
                    ((Viewbox)path.Parent).Child = null;
                    path.Margin = new Thickness(6, 3, 6, 3);
                    path.Data = history.Draw();
                    row.Children.Add(path);
                }
            }
            var size = new Size(wide * shots, high * sounds.Length);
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
            var window = Program.LoadWindow();
            var receiver = new Receiver(a => a(), id => throw new Exception("Unexpected connection"));
            using (var panel = new PanelController(window, false, receiver))
            {
                if (!receiver.Reconnect || receiver.Busy || window.FindName("Retry") != null)
                    throw new Exception("Reconnecting should be automatic, without connecting on its own.");
                panel.Exit();
            }
            // The phone's own name wins. Anything missing falls back to the audio source's name.
            var phone = Guid.NewGuid();
            var names = new System.Collections.Generic.Dictionary<Guid, string> { [phone] = "Sam’s phone", [Guid.Empty] = "Wrong" };
            if (Bluetooth.PickName(phone, "iPhone", names) != "Sam’s phone" || Bluetooth.PickName(Guid.NewGuid(), "iPhone", names) != "iPhone" ||
                Bluetooth.PickName(Guid.Empty, "iPhone", names) != "iPhone") throw new Exception("Wrong phone name.");
            names[phone] = " ";
            if (Bluetooth.PickName(phone, "iPhone", names) != "iPhone") throw new Exception("An empty name should fall back.");
            Console.WriteLine("Automatic reconnect and phone names passed.");
        }

        static void CheckStartup()
        {
            // Exercise the checkbox against a disposable key outside Windows startup settings.
            string testKey = @"Software\SideplayTest-" + Guid.NewGuid().ToString("N");
            const string path = @"C:\Sample Apps\Sideplay.exe";
            string off = testKey + @"\Approved";
            var startup = new StartupSetting(testKey, path, off);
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
                using (var panel = new PanelController(secondWindow, false, startupSetting: new StartupSetting(testKey, path, off)))
                {
                    var toggle = (CheckBox)secondWindow.FindName("StartWithWindows");
                    if (toggle.IsChecked != true) throw new Exception("Startup preference did not persist.");
                    toggle.IsChecked = false;
                    toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    if (startup.Enabled) throw new Exception("Startup entry was not removed.");
                    // Turned off in Task Manager, then ticked again here.
                    startup.Enabled = true;
                    using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(off))
                    {
                        key.SetValue("Sideplay", new byte[] { 2, 0, 0, 0 });
                        if (!startup.Enabled) throw new Exception("An approved entry is on.");
                        key.SetValue("Sideplay", new byte[] { 3, 0, 0, 0 });
                        if (startup.Enabled) throw new Exception("An entry turned off in Windows should show as off.");
                    }
                    startup.Enabled = true;
                    if (!startup.Enabled) throw new Exception("Ticking the box should turn the entry on for real.");
                    panel.Exit();
                }
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testKey, false); }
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
                Console.WriteLine($"Playback sources: {phones.Items.OfType<PlaybackSource>().Count(p => p.Kind == "Phone")}");
                Console.WriteLine("Selected: " + (phones.SelectedItem as PlaybackSource)?.Name);
                // Read-only: finds the matching call device without asking for access.
                foreach (var phone in phones.Items.OfType<PlaybackSource>().Where(p => p.Kind == "Phone"))
                    Console.WriteLine("Call device matches the phone: " + (await CallPhone.Find(phone.Id) != null));
                Console.WriteLine("Call setup: " + new CallSetup().Read() + ", embedded package: " +
                    (typeof(Program).Assembly.GetManifestResourceStream("Calls.msix")?.Length > 0));
                Console.WriteLine("Windows output: " + ((TextBlock)window.FindName("Output")).Text);
                Console.WriteLine("Status: " + ((TextBlock)window.FindName("Status")).Text);
                if (!((Button)window.FindName("Action")).IsEnabled)
                    throw new Exception("Unexpected Connect button state.");
                await Render(window, @"obj\preview.png");
            }
        }

        // The open list hangs in its own window, so its content is drawn by itself.
        internal static async Task RenderList(Window window, string path)
        {
            await Render(window, @"obj\connected.png");
            var phones = (ComboBox)window.FindName("Phones");
            window.ShowInTaskbar = window.ShowActivated = false;
            window.Opacity = 0;
            window.Show();
            phones.IsDropDownOpen = true;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var popup = (System.Windows.Controls.Primitives.Popup)phones.Template.FindName("PART_Popup", phones);
            var body = (FrameworkElement)popup.Child;
            var picture = new DrawingVisual();
            using (var draw = picture.RenderOpen())
                draw.DrawRectangle(new VisualBrush(body) { Stretch = Stretch.None }, null, new Rect(0, 0, body.ActualWidth, body.ActualHeight));
            var bitmap = new RenderTargetBitmap((int)body.ActualWidth, (int)body.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(picture);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) encoder.Save(file);
            phones.IsDropDownOpen = false;
            window.Hide();
        }

        internal static async Task Render(Window window, string path, double scale = 1)
        {
            {
                var body = (FrameworkElement)window.Content;
                body.Measure(new Size(480, double.PositiveInfinity));
                int height = (int)Math.Ceiling(body.DesiredSize.Height);
                body.Arrange(new Rect(0, 0, 480, height));
                body.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.Background);
                var bitmap = new RenderTargetBitmap((int)(480 * scale), (int)(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                bitmap.Render(body);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var file = File.Create(path)) encoder.Save(file);
            }
        }
    }
}
