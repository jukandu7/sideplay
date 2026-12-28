using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Sideplay
{
    internal enum Phase { Idle, Connecting, Connected, Waiting }

    // All transitions are on the UI thread. An old Windows callback can arrive
    // after Disconnect or after a new attempt has already started.
    internal sealed class Receiver
    {
        private readonly Func<string, IPlayback> create;
        private readonly Action<Action> post;
        private readonly Func<TimeSpan, CancellationToken, Task> delay;
        private CancellationTokenSource session;
        private IPlayback current;
        private bool reconnect;
        private bool opened;
        private readonly Stopwatch sinceRelease = new Stopwatch();
        private static readonly TimeSpan ReopenGap = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan Confirmation = TimeSpan.FromSeconds(1);
        private string source;
        internal string Source => source;
        private int retries;
        // Windows usually reports its own timeout first.
        internal TimeSpan OpenLimit = TimeSpan.FromSeconds(30);
        // Right after a restart, Windows can refuse the phone's audio for a few seconds.
        private static readonly int[] RestoreGaps = { 2, 4, 8, 12 };

        public event Action<string> Updated;
        public Phase State { get; private set; }
        public bool Busy => State != Phase.Idle;
        // True while bringing back the connection from before a restart.
        public bool Restoring { get; private set; }
        // True while an established connection is reopened. It still counts as connected.
        public bool Refreshing { get; private set; }
        public bool Linked => State == Phase.Connected || Refreshing;
        public bool Reconnect
        {
            get => reconnect;
            set
            {
                reconnect = value;
                if (!value && (State == Phase.Waiting || (State == Phase.Connecting && retries > 0)))
                    Stop();
            }
        }

        public Receiver(Action<Action> post, Func<string, IPlayback> create,
                        Func<TimeSpan, CancellationToken, Task> delay = null)
        {
            this.post = post;
            this.create = create;
            this.delay = delay ?? Task.Delay;
        }

        public void Connect(string id, bool restore = false)
        {
            if (Busy) return;
            session = new CancellationTokenSource();
            source = id;
            opened = false;
            retries = 0;
            Restoring = restore;
            _ = Attempt(session.Token);
        }

        // Closes and reopens the current connection. If that fails, the usual retries take over.
        public void Refresh()
        {
            if (State != Phase.Connected) return;
            session.Cancel();
            session.Dispose();
            session = new CancellationTokenSource();
            retries = 0;
            Refreshing = true;
            Release();
            _ = Attempt(session.Token);
        }

        private async Task Attempt(CancellationToken token)
        {
            State = Phase.Connecting;
            string failure;
            bool earlyClose = false;
            try
            {
                // Windows can still be tearing down the A2DP endpoint after Dispose returns.
                if (retries == 0 && sinceRelease.IsRunning)
                {
                    var remaining = ReopenGap - sinceRelease.Elapsed;
                    if (remaining > TimeSpan.Zero)
                    {
                        Updated?.Invoke(Refreshing ? "Getting your phone’s sound back after the call…" : "Waiting for Bluetooth to finish disconnecting…");
                        await delay(remaining, token);
                        if (token.IsCancellationRequested) return;
                    }
                }
                Updated?.Invoke(Refreshing ? "Getting your phone’s sound back after the call…" : Restoring ? "Connecting to your phone…" : retries > 0 ? "Reconnecting to your phone…" : "Opening the Bluetooth audio connection…");
                var device = create(source);
                current = device;
                device.Changed += () => post(() => CheckState(device));
                var start = device.Start();
                if (await Task.WhenAny(start, Task.Delay(OpenLimit, token)) == start) failure = await start;
                else
                {
                    _ = start.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    failure = "Windows took too long to open the connection. Try again.";
                }
                if (token.IsCancellationRequested) return;
                if (failure == null)
                {
                    // OpenAsync can succeed even when the audio link immediately closes.
                    opened = true;
                    if (!Refreshing) Updated?.Invoke("Checking the Bluetooth audio connection…");
                    await delay(Confirmation, token);
                    if (token.IsCancellationRequested) return;
                    if (device.Open)
                    {
                        retries = 0;
                        Restoring = Refreshing = false;
                        State = Phase.Connected;
                        Updated?.Invoke($"Choose {Environment.MachineName} as your phone’s audio output. " +
                            "On Android, enable Media audio for this PC. On iPhone, use Control Center.");
                        return;
                    }
                    earlyClose = true;
                    failure = "The Bluetooth audio link closed during setup.";
                }
            }
            catch (Exception ex)
            {
                failure = $"Check Bluetooth and close other receiver apps. (0x{ex.HResult:X8})";
            }
            if (!token.IsCancellationRequested) Lost(failure, earlyClose);
        }

        // Poll as a fallback for missed StateChanged events, including in the tray.
        internal void VerifyLink() => CheckState(current, polling: true);

        private void CheckState(IPlayback device, bool polling = false)
        {
            if (State != Phase.Connected || current != device) return;
            try { if (device.Open) return; }
            catch (Exception ex)
            {
                // A state change may signal a released device. A failed poll
                // alone does not establish that the connection was closed.
                if (polling)
                {
                    Debug.WriteLine("Bluetooth state unavailable: " + ex.Message);
                    return;
                }
            }
            Lost("The Bluetooth audio connection dropped.");
        }

        private void Lost(string reason, bool earlyClose = false)
        {
            Refreshing = false;
            if (Restoring && retries < RestoreGaps.Length)
            {
                State = Phase.Waiting;
                Release();
                Updated?.Invoke("Connecting to your phone…");
                _ = RetryAfter(RestoreGaps[retries++], session.Token);
                return;
            }
            Restoring = false;
            // Give an unstable manual open one more attempt. Only the opt-in setting
            // allows ongoing retries or recovery after an established link drops.
            bool retrySetup = earlyClose && retries == 0;
            if (!retrySetup && (!reconnect || !opened))
            {
                Stop(reason);
                return;
            }
            State = Phase.Waiting;
            Release();
            int seconds = new[] { 3, 8, 15, 30 }[Math.Min(3, retries++)];
            Updated?.Invoke($"{reason} Retrying in {seconds} seconds.");
            _ = RetryAfter(seconds, session.Token);
        }

        private async Task RetryAfter(int seconds, CancellationToken token)
        {
            try { await delay(TimeSpan.FromSeconds(seconds), token); }
            catch (OperationCanceledException) { return; }
            if (!token.IsCancellationRequested) await Attempt(token);
        }

        public void Stop(string reason = null)
        {
            State = Phase.Idle;
            Restoring = Refreshing = false;
            session?.Cancel();
            session?.Dispose();
            session = null;
            Release();
            Updated?.Invoke(reason);
        }

        private void Release()
        {
            var old = current;
            current = null;
            if (old == null) return;
            try { old.Dispose(); }
            catch (Exception) { /* Already disconnected by Windows. */ }
            sinceRelease.Restart();
        }
    }
}
