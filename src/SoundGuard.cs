using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace Sideplay
{
    // What Windows knows about the connected phone's sound.
    internal interface IPhoneSound
    {
        // The phone is sending, whether or not its sound gets through.
        bool Streams();
        float Level();
        // The phone's own active entry in the volume mixer, or null.
        IMixerEntry Entry();
        // What the last search for the entry found instead, for the log.
        string Seen { get; }
    }

    internal interface IMixerEntry
    {
        bool Muted { get; set; }
    }

    // Windows can get stuck passing on the phone's sound: the phone sends, but nothing arrives.
    // This was seen after connecting while nothing played. Muting and unmuting the phone's
    // entry in the volume mixer frees it at once, without a new connection.
    internal sealed class SoundGuard : IDisposable
    {
        // A healthy stream had sound after 0.8 seconds in a test. After a call a stream is usually stuck.
        internal TimeSpan Patience = TimeSpan.FromSeconds(1), AfterCall = TimeSpan.FromSeconds(.8), Again = TimeSpan.FromSeconds(.4);
        // On this PC a short mute freed a new connection, but never a stream after a call.
        internal TimeSpan ShortHush = TimeSpan.FromSeconds(.2), Hush = TimeSpan.FromSeconds(1);
        // Looks more often only while a new stream is still silent.
        internal TimeSpan Step = TimeSpan.FromMilliseconds(150), Close = TimeSpan.FromMilliseconds(50);
        // The pace once the phone's mixer entry stays missing.
        internal TimeSpan Slow = TimeSpan.FromSeconds(2);
        internal const int MostTries = 3;
        private readonly Func<string, Task<IPhoneSound>> open;
        private readonly Func<bool> onCall;
        private readonly MuteNote note;
        private CancellationTokenSource session;
        private Task work = Task.CompletedTask;
        private string source;
        private bool disposed;

        internal SoundGuard(Func<bool> onCall, Func<string, Task<IPhoneSound>> open = null, MuteNote note = null)
        {
            this.onCall = onCall;
            this.open = open ?? PhoneSound.Open;
            this.note = note ?? new MuteNote();
        }

        // Call on the UI thread. Null means no phone is connected.
        internal void Follow(string phone)
        {
            if (disposed || phone == source) return;
            source = phone;
            session?.Cancel();
            session = null;
            if (phone == null) return;
            var token = (session = new CancellationTokenSource()).Token;
            var before = work;
            work = Task.Run(async () => { await before; await Watch(phone, token); });
        }

        private static async Task Pause(TimeSpan time, CancellationToken token)
        {
            try { await Task.Delay(time, token); }
            catch (OperationCanceledException) { }
        }

        private async Task Watch(string phone, CancellationToken token)
        {
            IPhoneSound sound = null;
            var stream = new StreamWatch(Patience, AfterCall, Again, MostTries, Slow);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan? freed = null;
            TimeSpan began = TimeSpan.Zero;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (sound == null)
                    {
                        sound = await open(phone);
                        // Undo a mute that a crash left behind.
                        if (sound != null && note.Left && sound.Entry() is IMixerEntry left) { left.Muted = false; note.Left = false; }
                    }
                    if (sound != null)
                    {
                        bool streams = sound.Streams();
                        float level = streams ? sound.Level() : 0;
                        bool call = onCall();
                        var now = clock.Elapsed;
                        if (freed != null && (level > 0 || !streams || call))
                        {
                            CallLog.Write(level > 0 ? $"phone sound: back after try {stream.Tries}, {Seconds(now - freed.Value)} after the mute, {Seconds(now - began)} silent in total" :
                                $"phone sound: never came, {(call ? "a call began" : "the phone stopped sending")} after {Seconds(now - began)}");
                            freed = null;
                        }
                        if (stream.Stuck(streams, level, call, now))
                        {
                            began = stream.Began;
                            if (Free(sound, stream, now, token)) freed = clock.Elapsed;
                        }
                    }
                }
                catch (Exception)
                {
                    // An endpoint can disappear while Windows opens or closes it.
                    sound = null;
                }
                await Pause(sound == null ? TimeSpan.FromSeconds(2) : stream.Waiting ? Close : Step, token);
            }
        }

        private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + " s";

        // True when the phone's entry was muted and unmuted.
        private bool Free(IPhoneSound sound, StreamWatch stream, TimeSpan now, CancellationToken token)
        {
            var entry = sound.Entry();
            if (entry == null)
            {
                // Nothing was tried, so this doesn't use up a try. Logged once for each stream.
                if (stream.Missed() == 1) CallLog.Write("phone sound: stuck, no active mixer entry, seen: " + sound.Seen);
                return false;
            }
            int looks = stream.Found();
            if (looks > 0) CallLog.Write($"phone sound: mixer entry there after {looks} looks, {Seconds(now - stream.Began)} after the start");
            // A phone the user muted stays muted.
            if (entry.Muted) { CallLog.Write("phone sound: stuck, but muted by the user"); return false; }
            // Finding the entry takes a moment. Sound or a call may have come since.
            if (token.IsCancellationRequested || onCall() || sound.Level() > 0) return false;
            CallLog.Write($"phone sound: stuck, try {stream.Tries}, {Seconds(now - stream.Began)} after the start" + (stream.Called ? ", after a call" : ""));
            var most = stream.Tries == 1 && !stream.Called ? ShortHush : Hush;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string end = "";
            note.Left = true;
            try
            {
                entry.Muted = true;
                // Closing, disconnecting, a call or returning sound ends the wait early.
                while (clock.Elapsed < most && end == "")
                {
                    var rest = most - clock.Elapsed;
                    if (token.WaitHandle.WaitOne(rest <= TimeSpan.Zero ? TimeSpan.Zero : rest < Close ? rest : Close)) end = ", ended by disconnecting";
                    else if (onCall()) end = ", ended by a call";
                    else if (sound.Level() > 0) end = ", sound came while muted";
                }
            }
            finally
            {
                // The entry is always unmuted.
                entry.Muted = false;
                note.Left = false;
            }
            CallLog.Write("phone sound: muted for " + Seconds(clock.Elapsed) + end);
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            Follow(null);
            disposed = true;
            // Never waits for the UI thread, so this cannot deadlock.
            try { work.Wait(TimeSpan.FromSeconds(2)); }
            catch (AggregateException) { }
        }
    }

    // Decides when a stream is stuck: it started, but none of its sound ever arrived.
    // Once sound has arrived, silence is just a pause.
    internal sealed class StreamWatch
    {
        // Quick looks for a missing mixer entry before the slow pace.
        private const int QuickLooks = 3;
        private readonly TimeSpan patience, afterCall, again, slow;
        private readonly int most;
        private int missed;
        private TimeSpan? since;
        private bool heard;
        internal int Tries { get; private set; }
        // When this stream started.
        internal TimeSpan Began { get; private set; }
        // No sound has arrived since the last call.
        internal bool Called { get; private set; }
        // A stream is still silent and more tries are left.
        internal bool Waiting => since != null && !heard && Tries < most && missed < QuickLooks;

        internal StreamWatch(TimeSpan patience, TimeSpan afterCall, TimeSpan again, int most, TimeSpan? slow = null)
        {
            this.patience = patience;
            this.afterCall = afterCall;
            this.again = again;
            this.most = most;
            this.slow = slow ?? TimeSpan.FromSeconds(2);
        }

        // The last try found no mixer entry, so it doesn't count. Returns how many looks missed it.
        internal int Missed()
        {
            Tries--;
            return ++missed;
        }

        // The mixer entry is there. Returns how many looks missed it before.
        internal int Found()
        {
            int before = missed;
            missed = 0;
            return before;
        }

        private TimeSpan Wait => missed >= QuickLooks ? slow : missed > 0 || Tries > 0 ? again : Called ? afterCall : patience;

        internal bool Stuck(bool streams, float level, bool call, TimeSpan now)
        {
            Called |= call;
            if (!streams || call)
            {
                since = null;
                heard = false;
                Tries = 0;
                missed = 0;
                return false;
            }
            if (level > 0) { heard = true; Called = false; }
            if (since == null)
            {
                since = now;
                if (Tries == 0 && missed == 0) Began = now;
            }
            if (heard || Tries >= most || now - since < Wait) return false;
            // The next wait starts at the next look, after the mute.
            since = null;
            Tries++;
            return true;
        }
    }

    // Remembers a mute in progress, because Windows keeps it if Sideplay ends in between.
    internal class MuteNote
    {
        private readonly string path;
        internal MuteNote(string path = LastSession.DefaultKey) { this.path = path; }

        internal virtual bool Left
        {
            get
            {
                try { using (var key = Registry.CurrentUser.OpenSubKey(path)) return key?.GetValue("Unmute") != null; }
                catch (Exception) { return false; }
            }
            set
            {
                try
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(path))
                        if (value) key.SetValue("Unmute", 1, RegistryValueKind.DWord);
                        else key.DeleteValue("Unmute", false);
                }
                catch (Exception) { /* Only matters after a crash within that second. */ }
            }
        }
    }
}
