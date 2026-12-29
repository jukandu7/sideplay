using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Sideplay
{
    // Closing, cleaning up and the update button. Uses its own names, keys and folder, and no network.
    internal static class InstallTests
    {
        private static void Require(bool ok, string what) { if (!ok) throw new Exception("Setup support: " + what); }

        internal static async Task Run()
        {
            CheckClose();
            CheckClean();
            var times = new StartTimes();
            times.Step("a", TimeSpan.FromSeconds(.1));
            times.Step("b", TimeSpan.FromSeconds(8.1));
            Require(times.Finish(TimeSpan.FromSeconds(8.2)) == "slow start, 8.2 s: b 8.0 s" && times.Finish(TimeSpan.FromSeconds(9)) == null, "a slow step is noted once");
            var quick = new StartTimes();
            quick.Step("a", TimeSpan.FromSeconds(.2));
            Require(quick.Finish(TimeSpan.FromSeconds(.4)) == null, "a quick start is not noted");
            await CheckUpdates();
            Console.WriteLine("Simulated closing for setup, uninstall clean-up and update button passed.");
        }

        private static void CheckClose()
        {
            string id = Guid.NewGuid().ToString("N"), show = @"Local\SideplayTest.Show." + id, exit = @"Local\SideplayTest.Exit." + id;
            var brief = TimeSpan.FromMilliseconds(200);
            Require(Installed.Close(show, exit, brief), "nothing runs");
            var running = new EventWaitHandle(false, EventResetMode.AutoReset, show);
            Require(!Installed.Close(show, exit, brief), "an old version can't be asked");
            using (var asked = new EventWaitHandle(false, EventResetMode.AutoReset, exit))
            {
                var app = Task.Run(() => { bool heard = asked.WaitOne(5000); running.Dispose(); return heard; });
                Require(Installed.Close(show, exit, TimeSpan.FromSeconds(8)) && app.Result, "the running copy leaves");
            }
        }

        private static void CheckClean()
        {
            string key = @"Software\SideplayTest-" + Guid.NewGuid().ToString("N");
            string run = key + @"\Run", settings = key + @"\Settings", logs = Path.Combine(Path.GetTempPath(), "SideplayTest-" + Guid.NewGuid().ToString("N"));
            const string mine = @"C:\Sample Apps\Sideplay.exe", other = @"C:\Other\Sideplay.exe";
            try
            {
                Directory.CreateDirectory(logs);
                File.WriteAllText(Path.Combine(logs, "steps.log"), "sample");
                Registry.CurrentUser.CreateSubKey(settings).Dispose();
                var startup = new StartupSetting(run, mine, key + @"\Approved") { Enabled = true };
                Require(Installed.Clean(startup, settings, logs) && !startup.Enabled && !Directory.Exists(logs), "everything removed");
                using (var left = Registry.CurrentUser.OpenSubKey(settings)) Require(left == null, "settings removed");
                var foreign = new StartupSetting(run, other, key + @"\Approved") { Enabled = true };
                Require(Installed.Clean(startup, settings, logs) && foreign.Enabled, "another copy's startup entry stays, and a second run is fine");
                Require(foreign.EntryFolder == @"C:\Other" && startup.EntryFolder == @"C:\Other", "whose entry it is");
                startup.TakeOver();
                Require(startup.Enabled && !foreign.Enabled, "setup takes over the startup entry");
                startup.Enabled = false;
                startup.TakeOver();
                Require(!startup.Enabled && startup.EntryFolder == null, "no entry stays no entry");
                foreach (bool on in new[] { true, false })
                {
                    foreign.Enabled = true;
                    Require(Installed.SetStartup(startup, on ? "on" : "off") == 0 && startup.Enabled == on && startup.EntryFolder == (on ? @"C:\Sample Apps" : null),
                        "the choice in the setup");
                    Require(Installed.SetStartup(startup, "keep") == 0 && startup.Enabled == on, "an update keeps it");
                }
                Registry.CurrentUser.CreateSubKey(settings).Dispose();
                Directory.CreateDirectory(logs);
                Require(Installed.Clean(startup, null, logs) && Directory.Exists(logs), "shared settings and log stay");
                using (var left = Registry.CurrentUser.OpenSubKey(settings)) Require(left != null, "shared settings stay");
                const string here = @"C:\Installed";
                string loose = Path.Combine(logs, "Loose");
                Directory.CreateDirectory(loose);
                Require(!Installed.Shared(here, null, null) && !Installed.Shared(here, here + "\\", here) &&
                    !Installed.Shared(here, loose, null), "a deleted copy doesn't count");
                File.WriteAllText(Path.Combine(loose, "Sideplay.exe"), "sample");
                Require(Installed.Shared(here, loose, null) && Installed.Shared(here, here, loose), "another copy is noticed");
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(key, false);
                if (Directory.Exists(logs)) Directory.Delete(logs, true);
            }
        }

        private static async Task CheckUpdates()
        {
            Updates With(string answer) => new Updates(new Version(1, 5, 0, 0), () => Task.FromResult(answer));
            string Tag(string tag) => "{\"id\":1,\"tag_name\": \"" + tag + "\",\"name\":\"Sideplay\"}";
            Require(await With(Tag("v1.5.1")).Newer() == new Version(1, 5, 1), "a newer release");
            Require(await With(Tag("v1.10.0")).Newer() != null, "numbers, not text");
            foreach (var none in new[] { Tag("v1.5.0"), Tag("v1.4.22"), Tag("latest"), Tag("v2"), "", null })
                Require(await With(none).Newer() == null, "nothing newer");
            Require(await new Updates(new Version(1, 5, 0, 0), () => throw new Exception("Simulated")).Newer() == null, "offline is quiet");
            // The app builds its panel before the event loop, where answers arrive on another thread.
            var early = Program.LoadWindow();
            var context = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            PanelController first;
            try { first = new PanelController(early, false, updates: new Updates(new Version(1, 5, 0, 0), async () => { await Task.Delay(20); return Tag("v1.5.1"); })); }
            finally { SynchronizationContext.SetSynchronizationContext(context); }
            using (first)
            {
                var found = (Button)early.FindName("Update");
                for (int i = 0; found.Visibility != Visibility.Visible && i < 200; i++) await Task.Delay(10);
                Require(found.Visibility == Visibility.Visible, "the first check at app start shows the button");
                first.Exit();
            }
            var window = Program.LoadWindow();
            using (var panel = new PanelController(window, false))
            {
                var button = (Button)window.FindName("Update");
                int opened = 0;
                panel.OpenUpdate = () => opened++;
                await panel.CheckUpdate(With(Tag("v1.5.0")));
                Require(button.Visibility == Visibility.Collapsed, "hidden without an update");
                await panel.CheckUpdate(With(Tag("v1.6.0")));
                Require(button.Visibility == Visibility.Visible && (string)button.Content == "Get Sideplay 1.6.0", "shown with the number");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(opened == 1, "opens the download");
                panel.Exit();
            }
        }
    }
}
