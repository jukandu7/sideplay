using System;
using System.Collections.Generic;
using System.Linq;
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
            public bool Failed => Broken;
            public void Dispose() => Closed = true;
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

        internal static async Task Run()
        {
            CheckSpeech();
            var window = Program.LoadWindow();
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Opacity = 0;
            var area = (FrameworkElement)window.FindName("CallDetails");
            var button = (Button)window.FindName("MicTest");
            var text = (TextBlock)window.FindName("MicResult");
            var wave = (System.Windows.Shapes.Path)((Panel)window.FindName("MicWave")).Children[1];
            void Click() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var opened = new List<FakeMic>();
            FakeMic.Now = 0;
            using (var test = new MicTest(window, area, real => { var mic = new FakeMic(real); opened.Add(mic); return mic; },
                TimeSpan.FromMilliseconds(2500), TimeSpan.FromMilliseconds(250)))
            {
                window.Show();
                area.Visibility = Visibility.Visible;
                test.Update();
                Require(opened.Count == 0 && text.Text == MicTest.Idle, "nothing opens the mic without a click");

                string flat = wave.Data.ToString();
                Click();
                Require(test.Testing && opened.Count == 1 && opened[0].Test && (string)button.Content == "Stop", "start");
                await Until(() => text.Text == MicTest.Quiet, "warn about silence");
                FakeMic.Now = .4f;
                Require(test.Testing, "still listening");
                await Until(() => text.Text == MicTest.Heard && wave.Data.ToString() != flat, "show sound");
                await Until(() => !test.Testing, "stop by itself");
                Require(opened[0].Closed && text.Text == MicTest.Heard && wave.Data.ToString() == flat, "keep the result and close the mic");

                Click();
                Click();
                Require(!test.Testing && opened.Count == 2 && opened[1].Closed, "stop button");
                Click();
                test.MicChanged();
                Require(opened.Count == 4 && opened[2].Closed && !opened[3].Closed && test.Testing, "follow another mic");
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
                Require(opened[5].Closed && !test.Testing && !button.IsEnabled, "a call takes the mic");
                Click();
                Require(opened.Count == 6, "no test during a call");
                test.SetCall(true, true);
                Require(opened.Count == 7 && !opened[6].Test && test.Watching && !test.Testing, "only read the level during a call");
                await Until(() => wave.Data.ToString() != flat, "show the level during a call");
                test.SetCall(false, false);
                Require(opened[6].Closed && button.IsEnabled && text.Text == MicTest.Idle, "clear after the call");

                FakeMic.Broken = true;
                Click();
                await Until(() => text.Text == MicTest.Failed, "explain a blocked mic");
                Require(!test.Testing && opened.All(m => m.Closed), "failure closes the mic");
                FakeMic.Broken = false;
                Click();
            }
            Require(opened.All(m => m.Closed), "exit closes the mic");
            window.Close();
            Console.WriteLine("Simulated mic test, silence, auto stop, calls, blocked mic and hiding passed.");
        }
    }
}
