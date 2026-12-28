using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading.Tasks;

namespace Sideplay
{
    // After a call on this PC, the phone's music can stay stuck: Windows reports an open
    // connection, but no sound arrives until it is opened again. So once the call is over,
    // the music connection is reopened, unless music already plays. Calls stay connected.
    internal sealed class AfterCall : IDisposable
    {
        private readonly Receiver receiver;
        private readonly Func<CallState> state;
        private readonly Func<bool> anyCall;
        private readonly Func<string, Task<ILevel>> find;
        private readonly Action reopened;
        private readonly TimeSpan quiet;
        private bool running, disposed, called;

        internal AfterCall(Receiver receiver, Func<CallState> state, Func<bool> anyCall, Action reopened,
                           Func<string, Task<ILevel>> find = null, TimeSpan? quiet = null)
        {
            this.receiver = receiver;
            this.state = state;
            this.anyCall = anyCall;
            this.reopened = reopened;
            this.find = find ?? (async id => await PhoneMeter.Find(id));
            // Long enough for the call's own sound to close.
            this.quiet = quiet ?? TimeSpan.FromSeconds(1);
        }

        // Call on the UI thread whenever the call state changes.
        internal async void Check()
        {
            if (disposed || state() != CallState.Here) return;
            called = true;
            if (running) return;
            running = true;
            try { while (called && !disposed) await Follow(receiver.Source); }
            catch (Exception ex) { CallLog.Write("music after call failed", ex); }
            finally { running = false; }
        }

        private bool Gone(string phone) => disposed || !receiver.Linked || receiver.Source != phone ||
            state() == CallState.Off || state() == CallState.Problem;

        // Ringing and held calls count too, and Windows can briefly lose sight of a call.
        private bool Over => state() == CallState.Ready && !anyCall();

        private async Task Follow(string phone)
        {
            var clock = new Stopwatch();
            var ear = new Ear(find, phone);
            try
            {
                while (!clock.IsRunning || clock.Elapsed < quiet)
                {
                    await Task.Delay(50);
                    if (Gone(phone)) { called = false; return; }
                    if (!Over) { clock.Reset(); ear.Forget(); continue; }
                    if (!clock.IsRunning) clock.Start();
                    if (await ear.Hears()) { called = false; CallLog.Write("music after call: plays by itself"); return; }
                }
                called = false;
                if (Gone(phone) || !Over || receiver.State != Phase.Connected) return;
                CallLog.Write("music after call: silent, reopening");
                receiver.Refresh();
                while (receiver.Refreshing) await Task.Delay(50);
                if (disposed || receiver.State != Phase.Connected || receiver.Source != phone) return;
                CallLog.Write("music after call: open again after " + Seconds(clock));
                reopened();
                // Only for the log. The phone may simply not be playing.
                ear.Forget();
                var listening = Stopwatch.StartNew();
                while (listening.Elapsed < TimeSpan.FromSeconds(30))
                {
                    await Task.Delay(50);
                    if (Gone(phone) || !Over || called) return;
                    if (await ear.Hears()) { CallLog.Write("music after call: arrives after " + Seconds(clock)); return; }
                }
                CallLog.Write("music after call: none within 30 s");
            }
            finally { ear.Forget(); }
        }

        private static string Seconds(Stopwatch clock) => clock.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";

        public void Dispose() => disposed = true;

        // Windows can hold the last level when sound stops, so only a changing level counts.
        private sealed class Ear
        {
            private readonly Func<string, Task<ILevel>> find;
            private readonly string phone;
            private readonly HashSet<float> levels = new HashSet<float>();
            private readonly Stopwatch age = new Stopwatch();
            private ILevel meter;

            internal Ear(Func<string, Task<ILevel>> find, string phone) { this.find = find; this.phone = phone; }

            internal async Task<bool> Hears()
            {
                try
                {
                    // A meter from before the reopening can stay silent, so a new one is taken now and then.
                    if (meter == null && (!age.IsRunning || age.ElapsedMilliseconds > 1000) || age.ElapsedMilliseconds > 3000)
                    {
                        age.Restart();
                        var next = await find(phone);
                        meter?.Dispose();
                        meter = next;
                    }
                    float peak = meter?.Read() ?? 0;
                    if (peak > 0) levels.Add(peak);
                }
                catch (Exception) { meter?.Dispose(); meter = null; }
                return levels.Count >= 5;
            }

            internal void Forget()
            {
                meter?.Dispose();
                meter = null;
                age.Reset();
                levels.Clear();
            }
        }
    }
}
