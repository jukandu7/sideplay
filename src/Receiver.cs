using System;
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
        private bool reachedPhone;
        private string source;
        private int retries;

        public event Action<string> Updated;
        public Phase State { get; private set; }
        public bool Busy => State != Phase.Idle;
        public bool Reconnect
        {
            get => reconnect;
            set
            {
                reconnect = value;
                if (!value && (State == Phase.Waiting || (State == Phase.Connecting && reachedPhone)))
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

        public void Connect(string id)
        {
            if (Busy) return;
            session = new CancellationTokenSource();
            source = id;
            reachedPhone = false;
            retries = 0;
            _ = Attempt(session.Token);
        }

        private async Task Attempt(CancellationToken token)
        {
            State = Phase.Connecting;
            Updated?.Invoke(reachedPhone ? "Reconnecting to your phone…" : "Opening the Bluetooth audio connection…");
            string failure;
            try
            {
                var device = create(source);
                current = device;
                device.Changed += () => post(() => CheckState(device));
                failure = await device.Start();
                if (token.IsCancellationRequested) return;
                if (failure == null && device.Open)
                {
                    reachedPhone = true;
                    retries = 0;
                    State = Phase.Connected;
                    Updated?.Invoke($"Choose {Environment.MachineName} as your phone’s audio output. " +
                        "On Android, enable Media audio for this PC. On iPhone, use Control Center.");
                    return;
                }
                failure = failure ?? "The phone closed the audio connection.";
            }
            catch (Exception ex)
            {
                failure = $"Check Bluetooth and close other receiver apps. (0x{ex.HResult:X8})";
            }
            if (!token.IsCancellationRequested) Lost(failure);
        }

        private void CheckState(IPlayback device)
        {
            if (State != Phase.Connected || current != device) return;
            try { if (device.Open) return; }
            catch (Exception) { /* The Bluetooth stack may have released the device. */ }
            Lost("The phone disconnected.");
        }

        private void Lost(string reason)
        {
            if (!reconnect || !reachedPhone)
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
            try { old?.Dispose(); }
            catch (Exception) { /* Already disconnected by Windows. */ }
        }
    }
}
