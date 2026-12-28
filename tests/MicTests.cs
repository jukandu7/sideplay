using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Sideplay
{
    // Uses a pretend microphone. The check never opens a real one.
    internal static class MicTests
    {
        private sealed class FakeMic : IMicLevel
        {
            internal readonly bool Test;
            internal bool Closed;
            internal static float Now;
            internal static bool Broken;
            internal FakeMic(bool test) { Test = test; }
            // Rises and falls like speech.
            public float Level => Environment.TickCount % 600 < 250 ? Now * .02f : Now;
            internal static bool Slow;
            internal static int Code;
            public bool Ready => !Slow;
            public bool Failed => Broken;
            public int Error => Code;
            public MicClip Clip { get; internal set; }
            public void Dispose() => Closed = true;
        }

        internal static IMicLevel Pretend(bool test) => new FakeMic(test) { Clip = test ? Voice(100) : null };

        // Speech, and a playback that lasts until it is stopped.
        internal static void Speak(bool loud) => FakeMic.Now = loud ? .4f : 0;
        internal static IMicPlayer PretendPlay(MicClip clip) => new FakePlayer { Clip = clip };

        private sealed class FakePlayer : IMicPlayer
        {
            internal MicClip Clip;
            internal bool Closed, Ended, Broke;
            public float Level => .5f;
            public double Left => 2;
            public bool Done => Ended;
            public bool Failed => Broke;
            public int Error => unchecked((int)0x88890004);
            public void Dispose() => Closed = true;
        }

        // 16-bit mono at 1000 frames a second.
        private static readonly byte[] Shape = { 1, 0, 1, 0, 0xE8, 3, 0, 0, 0xD0, 7, 0, 0, 2, 0, 16, 0, 0, 0 };

        private static MicClip Voice(int frames)
        {
            var clip = new MicClip();
            clip.Begin(Shape);
            var data = Enumerable.Range(0, frames).Select(i => (short)i).ToArray();
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try { clip.Add(pin.AddrOfPinnedObject(), frames, false); }
            finally { pin.Free(); }
            clip.Mark(.3f);
            return clip;
        }

        private static void CheckClip()
        {
            var clip = Voice(100);
            clip.Add(IntPtr.Zero, 50, true);
            clip.Mark(.1f);
            var back = new short[200];
            var pin = GCHandle.Alloc(back, GCHandleType.Pinned);
            try
            {
                Require(clip.Rate == 1000 && clip.Frames == 150 && clip.Copy(10, pin.AddrOfPinnedObject(), 200) == 140, "keep the test");
                Require(back[0] == 10 && back[89] == 99 && back[90] == 0, "the same sound, then silence");
                Require(clip.LevelAt(50) == .3f && clip.LevelAt(120) == .1f && clip.LevelAt(200) == 0, "levels follow the sound");
                clip.Add(IntPtr.Zero, 20000, true);
                Require(clip.Frames == 15000, "never more than 15 seconds");
                clip.Begin(Shape);
                Require(clip.Frames == 0, "a reopened mic starts over");
                clip = Voice(100);
                clip.Wipe();
                clip.Begin(Shape);
                clip.Add(IntPtr.Zero, 10, true);
                Require(clip.Frames == 0 && clip.Copy(0, pin.AddrOfPinnedObject(), 10) == 0 && clip.LevelAt(0) == 0, "nothing left after wiping, and nothing new");
            }
            finally { pin.Free(); }
            Console.WriteLine("Simulated mic clip, limit and wiping passed.");
        }

        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Mic test failed: " + label);
        }

        private static async Task Until(Func<bool> ready, string label)
        {
            for (int i = 0; !ready() && i < 300; i++) await Task.Delay(10);
            Require(ready(), "timed out: " + label);
        }

        private static bool Hears(Func<int, float> level)
        {
            var speech = new SpeechCheck();
            for (int i = 0; i < 400; i++) speech.Add(level(i), i * .01);
            return speech.Heard;
        }

        private static void CheckSpeech()
        {
            Require(!Hears(i => 0), "silence is not speech");
            Require(!Hears(i => .006f + .003f * (i % 7) / 7), "room noise is not speech");
            Require(!Hears(i => .15f + .03f * (i % 5) / 5), "a loud steady hum is not speech");
            Require(!Hears(i => i < 23 ? 0 : i < 27 ? .01f : .06f), "steady noise after a slow start is not speech");
            Require(!Hears(i => i == 100 ? .9f : .004f), "one click is not speech");
            Require(Hears(i => i / 25 % 3 == 0 ? .004f : .12f), "speech with pauses");
            Require(Hears(i => i < 20 || i / 30 % 4 == 0 ? .02f : .3f), "speech over room noise");
            Console.WriteLine("Simulated speech, room noise, hum and click passed.");
        }

        private sealed class FakeSource : IMicSource
        {
            internal static int Live, Most, Opens;
            internal static int CloseMs;
            internal Func<float> Next = () => .3f;
            internal FakeSource() { Interlocked.Increment(ref Opens); int live = Interlocked.Increment(ref Live); if (live > Most) Most = live; }
            public float Read() => Next();
            public void Dispose() { Thread.Sleep(CloseMs); Interlocked.Decrement(ref Live); }
        }

        // The real opening logic with a pretend mic behind it.
        private static async Task CheckOpening()
        {
            var patience = TimeSpan.FromMilliseconds(600);
            var gap = TimeSpan.FromMilliseconds(30);
            Exception Refusal(uint code) => new COMException("Refused", unchecked((int)code));
            int tries = 0;
            MicLevel Start(Func<IMicSource> open) => new MicLevel(() => { Interlocked.Increment(ref tries); return open(); }, patience, gap);

            var level = Start(() => tries < 4 ? throw Refusal(0x88890004) : new FakeSource());
            await Until(() => level.Ready, "open on a later try");
            Require(tries == 4 && !level.Failed && level.Level == .3f, "quiet retry");
            level.Dispose();
            await Until(() => FakeSource.Live == 0, "close");

            level = Start(() => throw Refusal(0x8889000A));
            await Until(() => level.Failed, "give up");
            Require(!level.Ready && level.Error == unchecked((int)0x8889000A), "keep the reason");

            // A mic that drops is opened again.
            tries = 0;
            level = Start(() => { int left = tries == 1 ? 3 : int.MaxValue; return new FakeSource { Next = () => left-- > 0 ? .2f : throw Refusal(0x88890004) }; });
            await Until(() => tries == 2 && FakeSource.Live == 1, "reopen after a drop");
            Require(!level.Failed, "a short drop is not a failure");

            // The next mic waits until the last one has closed.
            FakeSource.CloseMs = 150;
            FakeSource.Most = 0;
            level.Dispose();
            level = Start(() => new FakeSource());
            await Until(() => level.Ready, "open after the last mic closed");
            Require(FakeSource.Most == 1, "never hold two mics");

            // Cancel while waiting for a turn, while retrying, and while Windows is still opening.
            int before = FakeSource.Opens;
            var waiting = Start(() => new FakeSource());
            waiting.Dispose();
            level.Dispose();
            await Until(() => FakeSource.Live == 0, "close again");
            FakeSource.CloseMs = 0;
            tries = 0;
            level = Start(() => throw Refusal(0x88890004));
            await Until(() => tries > 0, "first try");
            level.Dispose();
            int stopped = tries;
            var late = new ManualResetEventSlim();
            var slow = Start(() => { late.Wait(); return new FakeSource(); });
            await Until(() => tries > stopped, "slow open");
            slow.Dispose();
            stopped = tries;
            late.Set();
            await Task.Delay(120);
            Require(FakeSource.Live == 0 && FakeSource.Opens == before + 1 && tries == stopped && !level.Failed && !waiting.Ready, "cancel releases the mic");

            Require(MicTest.Explain(unchecked((int)0x80070005)).Contains("Privacy") && MicTest.Explain(unchecked((int)0x8889000A)).Contains("Another app") &&
                MicTest.Explain(unchecked((int)0x80070490)).Contains("isn’t connected") && MicTest.Explain(unchecked((int)0x88890004)).Contains("isn’t connected") &&
                MicTest.Explain(unchecked((int)0x80004002)).EndsWith("(0x80004002)") && !MicTest.Explain(unchecked((int)0x80004002)).Contains("Privacy"), "say the real reason");
            Console.WriteLine("Simulated mic retries, drops, switching and cancel passed.");
        }

        // Several threads look up the default mic and its meter at once. Opens no mic.
        private static async Task CheckLookups()
        {
            if (DefaultMic.Read(0) == null) return;
            var errors = new List<Exception>();
            void Look()
            {
                for (int i = 0; i < 100; i++)
                    try { using (var meter = new PhoneMeter(DefaultMic.Read(0))) meter.Read(); }
                    catch (Exception ex) { lock (errors) errors.Add(ex); }
            }
            var others = Enumerable.Range(0, 3).Select(i => Task.Run(Look)).ToArray();
            Look();
            await Task.WhenAll(others);
            if (errors.Count > 0) throw new Exception($"{errors.Count} mic lookups failed.", errors[0]);
            Console.WriteLine("400 overlapping mic lookups passed.");
        }

        internal static async Task Run()
        {
            CheckSpeech();
            CheckClip();
            const string one = "x{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}#y";
            Require(DefaultMic.Code(one) == DefaultMic.Code(one.ToUpperInvariant()) && DefaultMic.Code(one).Length == 8 && !DefaultMic.Code(one).Contains("1111") &&
                DefaultMic.Code(one) != DefaultMic.Code(one.Replace("5555}", "5556}")) && DefaultMic.Code("Headset") == "none", "a neutral code per mic");
            await CheckLookups();
            await CheckOpening();
            var window = Program.LoadWindow();
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Opacity = 0;
            var area = (FrameworkElement)window.FindName("CallDetails");
            var button = (Button)window.FindName("MicTest");
            var text = (TextBlock)window.FindName("MicResult");
            var row = (FrameworkElement)window.FindName("MicRow");
            var time = (TextBlock)window.FindName("MicTime");
            var bars = (Canvas)window.FindName("MicLevel");
            // How far the lit bars reach.
            double Lit() => ((System.Windows.Media.RectangleGeometry)bars.Children[1].Clip).Rect.Width;
            double Top(FrameworkElement part) => part.TranslatePoint(new Point(), area).Y;
            bool Shown(FrameworkElement part) => part.Visibility == Visibility.Visible;
            void Click() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var opened = new List<FakeMic>();
            var players = new List<FakePlayer>();
            FakeMic.Now = 0;
            string mic1 = "one";
            using (var test = new MicTest(window, area, real => { var mic = new FakeMic(real); if (real) mic.Clip = Voice(100); opened.Add(mic); return mic; },
                TimeSpan.FromMilliseconds(2500), TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(60),
                heard => { Require(opened.Last().Closed, "the mic closes before playback"); var player = new FakePlayer { Clip = heard }; players.Add(player); return player; }, () => mic1))
            {
                window.Show();
                area.Visibility = Visibility.Visible;
                test.Update();
                Require(opened.Count == 0 && text.Text == MicTest.Idle && Shown(row) && Shown(button) && !Shown(time) && (string)button.Content == "Test mic", "nothing opens the mic without a click");
                await Check.Render(window, @"obj\mic-idle.png");

                window.UpdateLayout();
                double height = area.ActualHeight, left = button.TranslatePoint(new Point(), area).X, idle = Top(button);
                Require(Lit() == 0 && bars.ActualWidth > 250, "a full row of unlit bars");
                Click();
                Require(test.Testing && opened.Count == 1 && opened[0].Test && Shown(time) && (string)button.Content == "Stop" && time.Text == "3 s", "start");
                window.UpdateLayout();
                Require(button.TranslatePoint(new Point(), area).X == left && Top(button) == idle && area.ActualHeight == height, "nothing moves when a test starts");
                await Until(() => text.Text == MicTest.Quiet, "warn about silence");
                foreach (var message in new[] { MicTest.Opening, MicTest.Listening, MicTest.Heard, MicTest.Quiet, MicTest.Faint, MicTest.Playing, MicTest.Changed })
                {
                    var line = new TextBlock { Style = text.Style, FontFamily = window.FontFamily, Text = message };
                    line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Require(line.DesiredSize.Width <= bars.ActualWidth, "one line, so the window never jumps: " + message);
                }
                FakeMic.Now = .4f;
                Require(test.Testing, "still listening");
                await Until(() => text.Text == MicTest.Heard && Lit() > 100, "show sound");
                await Check.Render(window, @"obj\mic-test-150.png", 1.5);
                await Check.Render(window, @"obj\mic-test.png");
                await Until(() => time.Text == "1 s", "count down");
                await Until(() => !test.Testing, "stop by itself");
                Require(opened[0].Closed && players.Count == 1 && test.Replaying && players[0].Clip.Frames == 100, "play it back once the time is up");
                Require(text.Text == MicTest.Playing && (string)button.Content == "Stop" && Shown(time) && time.Text == "2 s", "show the playback");
                window.UpdateLayout();
                Require(Top(button) == idle && area.ActualHeight == height, "nothing moves during playback");
                test.MicChanged();
                Require(text.Text == MicTest.Playing, "a mic change leaves the playback alone");
                await Until(() => Lit() > 100, "bars follow the playback");
                await Check.Render(window, @"obj\mic-playback.png");
                players[0].Ended = true;
                await Until(() => !test.Replaying, "playback ends");
                Require(players[0].Closed && players[0].Clip.Frames == 0, "forget the voice after playback");
                Require(opened[0].Closed && text.Text == MicTest.Heard && Lit() == 0 && Shown(button) && !Shown(time), "keep the result and close the mic");
                await Check.Render(window, @"obj\mic-result.png");

                Click();
                Click();
                Require(!test.Testing && opened.Count == 2 && opened[1].Closed && players.Count == 1 && opened[1].Clip.Frames == 0, "stop button, too early for a playback");
                Click();
                for (int i = 0; i < 3; i++) test.MicChanged();
                await Task.Delay(200);
                Require(opened.Count == 3 && test.Testing, "late news about the same mic changes nothing");
                mic1 = "two";
                for (int i = 0; i < 3; i++) test.MicChanged();
                await Until(() => !test.Testing, "another mic ends the test");
                Require(opened.Count == 3 && opened[2].Closed && opened[2].Clip.Frames == 0 && players.Count == 1 && text.Text == MicTest.Changed, "no playback of a test that was cut off");
                Click();
                Require(opened.Count == 4 && test.Testing, "test the new mic");
                window.Hide();
                Require(opened[3].Closed && !test.Testing, "hiding the window closes the mic");
                window.Show();
                Click();
                area.Visibility = Visibility.Collapsed;
                test.Update();
                Require(opened[4].Closed && !test.Testing, "collapsing closes the mic");
                area.Visibility = Visibility.Visible;

                Click();
                test.SetCall(true, false);
                Require(opened[5].Closed && !test.Testing && !Shown(row), "a call takes the mic");
                Click();
                Require(opened.Count == 6, "no test during a call");
                test.SetCall(true, true);
                Require(opened.Count == 7 && !opened[6].Test && test.Watching && !test.Testing, "only read the level during a call");
                await Until(() => Lit() > 0, "show the level during a call");
                int before7 = opened.Count;
                test.MicChanged();
                await Until(() => opened.Count == before7 + 1, "follow another mic during a call");
                Require(opened[6].Closed, "close the old one");
                opened.RemoveAt(6);
                Require(Shown(row) && !Shown(time) && !Shown(button), "only the bars during a call");
                await Task.Delay(700);
                await Check.Render(window, @"obj\mic-call.png");
                test.SetCall(false, false);
                Require(opened[6].Closed && Shown(row) && Shown(button) && text.Text == MicTest.Idle, "clear after the call");

                // Everything that ends a playback also wipes the voice.
                async Task<FakePlayer> Record()
                {
                    int before = players.Count;
                    Click();
                    await Until(() => text.Text == MicTest.Heard, "hear speech");
                    Click();
                    Require(players.Count == before + 1 && test.Replaying && !test.Testing, "stop plays it back");
                    return players.Last();
                }
                void Gone(FakePlayer player, string label) => Require(!test.Replaying && player.Closed && player.Clip.Frames == 0 && Lit() == 0, label);
                var playing = await Record();
                Click();
                Gone(playing, "stop ends the playback");
                Require(text.Text == MicTest.Heard && !Shown(time) && (string)button.Content == "Test mic", "then show the result");
                playing = await Record();
                window.Hide();
                Gone(playing, "hiding ends the playback");
                window.Show();
                playing = await Record();
                test.SetCall(true, false);
                Gone(playing, "a call ends the playback");
                test.SetCall(false, false);
                playing = await Record();
                playing.Broke = true;
                await Until(() => text.Text.Contains("0x88890004"), "say that playback failed");
                Gone(playing, "a failed playback is forgotten");
                FakeMic.Now = 0;
                int plays = players.Count;
                Click();
                await Task.Delay(1300);
                Click();
                Require(players.Count == plays && text.Text == MicTest.Quiet && opened.Last().Clip.Frames == 0, "silence is not played back");
                FakeMic.Now = .4f;

                // The test time starts only once the mic is open.
                FakeMic.Slow = true;
                Click();
                await Task.Delay(400);
                Require(test.Testing && text.Text == MicTest.Opening && time.Text == "3 s", "say the mic is opening");
                FakeMic.Slow = false;
                await Until(() => text.Text == MicTest.Listening, "ask for speech once open");
                Click();
                FakeMic.Broken = true;
                FakeMic.Code = unchecked((int)0x80070005);
                Click();
                await Until(() => text.Text == MicTest.Explain(FakeMic.Code), "explain a blocked mic");
                await Check.Render(window, @"obj\mic-blocked.png");
                await Check.Render(window, @"obj\mic-blocked-150.png", 1.5);
                Require(!test.Testing && opened.All(m => m.Closed), "failure closes the mic");
                FakeMic.Broken = false;
                Click();
                Require(text.Text == MicTest.Opening, "clear the old failure");
            }
            Require(opened.All(m => m.Closed), "exit closes the mic");
            window.Close();
            Console.WriteLine("Simulated mic test, playback, silence, auto stop, calls, blocked mic and hiding passed.");
        }
    }
}
