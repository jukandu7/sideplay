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
        // The phone's own entry in the volume mixer, or null.
        IMixerEntry Entry();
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
        // A healthy stream had sound after 0.8 seconds in a test.
        internal TimeSpan Patience = TimeSpan.FromSeconds(1.5), Again = TimeSpan.FromSeconds(.7), ShortHush = TimeSpan.FromSeconds(.2), Hush = TimeSpan.FromSeconds(1), Step = TimeSpan.FromMilliseconds(150);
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
            var stream = new StreamWatch(Patience, Again, MostTries);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            TimeSpan? freed = null;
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
                        if (level > 0 && freed != null)
                        {
                            CallLog.Write($"phone sound: back after try {stream.Tries}, " + (clock.Elapsed - freed.Value).TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
                            freed = null;
                        }
                        if (!streams) freed = null;
                        if (stream.Stuck(streams, level, onCall(), clock.Elapsed))
                        {
                            // A short mute is less to wait for. A longer one was enough in a test.
                            Free(sound, stream.Tries, token);
                            freed = clock.Elapsed;
                        }
                    }
                }
                catch (Exception)
                {
                    // An endpoint can disappear while Windows opens or closes it.
                    sound = null;
                }
                await Pause(sound == null ? TimeSpan.FromSeconds(2) : Step, token);
            }
        }

        private void Free(IPhoneSound sound, int number, CancellationToken token)
        {
            var entry = sound.Entry();
            // A phone the user muted stays muted.
            if (entry == null || entry.Muted) { CallLog.Write("phone sound: stuck, " + (entry == null ? "no mixer entry" : "but muted by the user")); return; }
            CallLog.Write("phone sound: stuck, try " + number);
            note.Left = true;
            try
            {
                entry.Muted = true;
                // Closing or disconnecting ends the wait, and the entry is always unmuted.
                token.WaitHandle.WaitOne(number == 1 ? ShortHush : Hush);
            }
            finally
            {
                entry.Muted = false;
                note.Left = false;
            }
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
        private readonly TimeSpan patience, again;
        private readonly int most;
        private TimeSpan? since;
        private bool heard;
        internal int Tries { get; private set; }

        internal StreamWatch(TimeSpan patience, TimeSpan again, int most) { this.patience = patience; this.again = again; this.most = most; }

        internal bool Stuck(bool streams, float level, bool call, TimeSpan now)
        {
            if (!streams || call)
            {
                since = null;
                heard = false;
                Tries = 0;
                return false;
            }
            heard |= level > 0;
            if (since == null) since = now;
            if (heard || Tries >= most || now - since < (Tries == 0 ? patience : again)) return false;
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
