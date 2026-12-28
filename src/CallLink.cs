using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Enumeration;

namespace Sideplay
{
    internal enum CallState { Off, Connecting, Ready, Here, OnPhone, Problem }

    internal sealed class CallInfo
    {
        internal readonly string Id, Detail;
        // Live is dialing or talking, never ringing or held.
        internal readonly bool Live, Here, Talking;
        internal CallInfo(string id, bool live, bool here, bool talking = true, string detail = null)
        {
            Id = id;
            Live = live;
            Here = here;
            Talking = live && talking;
            Detail = detail;
        }
    }

    internal interface ICallPhone
    {
        bool Registered { get; }
        Task<DeviceAccessStatus> Request();
        void Register();
        void Unregister();
        Task<bool> Connect();
        Task<bool> FindLine();
        Task<CallInfo[]> Calls();
        // Returns how it went, for the log.
        Task<string> Move(string call);
    }

    // Offers this PC for the connected phone's calls. Windows carries the sound and the
    // microphone. Every failure stays here, so calls can never interrupt music.
    internal sealed class CallLink : IDisposable
    {
        internal const string Denied = "Another app, such as Phone Link, handles this phone’s calls. Turn off Calls there, then reconnect.";
        internal const string Refused = "Windows didn’t allow access to this phone’s calls. Music still works.";
        internal const string Failed = "Couldn’t connect to this phone’s calls. Music still works. To try again, disconnect and reconnect.";
        internal const string NotOffered = "Windows doesn’t offer calls for this phone. Music still works. Removing the phone in Windows and pairing it again may help.";
        internal const string NoConnection = "Windows couldn’t connect to this phone’s calls. Music still works. Install any Windows updates, restart this PC, then reconnect.";

        // A step that failed and is already in the log. The message is for the panel.
        private sealed class StepFailed : Exception
        {
            internal StepFailed(string text) : base(text) { }
        }

        private readonly Action<Action> post;
        private readonly Func<string, Task<ICallPhone>> open;
        private readonly TimeSpan limit, interval, retry;
        private readonly CallMover mover;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private Task moving = Task.CompletedTask;
        private CancellationTokenSource session;
        private Task work;
        private string source;
        private bool disposed;

        internal event Action Changed;
        internal CallState State { get; private set; }
        internal string Problem { get; private set; }
        // Includes ringing and held calls, which leave the state at Ready.
        internal bool AnyCall => anyCall;
        private volatile bool anyCall;

        internal CallLink(Action<Action> post, Func<string, Task<ICallPhone>> open, Func<Task> sweep = null,
                          TimeSpan? limit = null, TimeSpan? interval = null, TimeSpan? retry = null, TimeSpan? pace = null)
        {
            this.post = post;
            this.open = open;
            this.limit = limit ?? TimeSpan.FromSeconds(8);
            this.interval = interval ?? TimeSpan.FromSeconds(.25);
            this.retry = retry ?? TimeSpan.FromSeconds(5);
            mover = new CallMover(pace ?? TimeSpan.FromSeconds(1));
            // Release anything an earlier crash left registered before starting.
            work = sweep == null ? Task.CompletedTask : Task.Run(sweep);
        }

        // Call on the UI thread. Null means no phone is connected.
        internal void Follow(string phone)
        {
            if (disposed || phone == source) return;
            source = phone;
            anyCall = false;
            session?.Cancel();
            session = null;
            if (phone != null)
            {
                var current = session = new CancellationTokenSource();
                var before = work;
                work = Task.Run(() => Run(phone, before, current));
            }
            Set(phone == null ? CallState.Off : CallState.Connecting, null);
        }

        private void Set(CallState state, string problem)
        {
            if (State == state && Problem == problem) return;
            State = state;
            Problem = problem;
            Changed?.Invoke();
        }

        private void Report(CancellationTokenSource from, CallState state, string problem = null) =>
            post(() => { if (!disposed && session == from) Set(state, problem); });

        private async Task Run(string phone, Task before, CancellationTokenSource current)
        {
            // The previous phone is released first.
            try { await Within(before, CancellationToken.None); }
            catch (Exception) { }
            for (int tries = 1; !current.IsCancellationRequested; tries++)
            {
                try
                {
                    string refused = await Attempt(phone, current, () => tries = 0);
                    if (refused != null) Report(current, CallState.Problem, refused);
                    return;
                }
                catch (Exception ex) when (!current.IsCancellationRequested)
                {
                    if (!(ex is StepFailed)) CallLog.Write("call setup failed", ex);
                    if (tries >= 3)
                    {
                        CallLog.Write("call setup: gave up");
                        Report(current, CallState.Problem, ex is StepFailed ? ex.Message : Failed);
                        return;
                    }
                    Report(current, CallState.Connecting);
                }
                catch (Exception) { return; }
                try { await Task.Delay(retry, current.Token); }
                catch (OperationCanceledException) { return; }
                CallLog.Write("call setup: try " + (tries + 1));
            }
        }

        private async Task<string> Attempt(string id, CancellationTokenSource current, Action ready)
        {
            var token = current.Token;
            token.ThrowIfCancellationRequested();
            var phone = await Step("open", Within(Task.Run(() => open(id)), token), token);
            if (phone == null) throw Fail("open: no call device", NotOffered);
            var access = await Step("access", Within(Task.Run(phone.Request), token), token);
            CallLog.Write("access " + access);
            if (access == DeviceAccessStatus.DeniedBySystem) return Denied;
            if (access != DeviceAccessStatus.Allowed) return Refused;
            Task registering = Task.CompletedTask;
            try
            {
                registering = Task.Run(() =>
                {
                    if (phone.Registered) phone.Unregister();
                    phone.Register();
                });
                await Step("call setup: register", Done(Within(registering, token)), token);
                if (!await Step("connect", Within(Task.Run(phone.Connect), token), token, NoConnection)) throw Fail("connect refused", NoConnection);
                CallLog.Write("connect ok");
                for (int looks = 1; !await Step("line", Within(Task.Run(phone.FindLine), token), token); looks++)
                {
                    if (looks >= 5) throw Fail("line not found", Failed);
                    await Task.Delay(interval, token);
                }
                CallLog.Write("line ok");
                await Step("call check", Done(Watch(phone, current, ready)), token);
                return null;
            }
            finally
            {
                // A registration that finishes late is still undone.
                var release = registering.ContinueWith(t => { if (phone.Registered) phone.Unregister(); }, TaskScheduler.Default);
                try { await Within(release, CancellationToken.None); }
                catch (Exception) { }
            }
        }

        private static StepFailed Fail(string step, string text)
        {
            CallLog.Write(step);
            return new StepFailed(text);
        }

        // Notes which step failed and its code. A disconnect meanwhile is no failure.
        private static async Task<T> Step<T>(string name, Task<T> work, CancellationToken token, string text = Failed)
        {
            try { return await work; }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                CallLog.Write(name + " failed", ex);
                throw new StepFailed(text);
            }
        }

        private static async Task<bool> Done(Task work) { await work; return true; }

        private async Task Watch(ICallPhone phone, CancellationTokenSource current, Action ready)
        {
            var token = current.Token;
            for (int misses = 0; ; )
            {
                CallInfo[] calls;
                try
                {
                    calls = await Within(Task.Run(phone.Calls), token);
                    misses = 0;
                    ready();
                }
                catch (Exception) when (!token.IsCancellationRequested && ++misses < 6)
                {
                    await Task.Delay(interval, token);
                    continue;
                }
                token.ThrowIfCancellationRequested();
                anyCall = calls.Length > 0;
                foreach (var call in mover.Due(calls, clock.Elapsed)) Move(phone, call);
                Report(current, calls.Any(c => c.Here) ? CallState.Here :
                    calls.Any(c => c.Live) ? CallState.OnPhone : CallState.Ready);
                await Task.Delay(interval, token);
            }
        }

        // One request at a time. A slow one never holds up the next check.
        private void Move(ICallPhone phone, CallInfo call)
        {
            string step = "call request at " + mover.Age(call.Id, clock.Elapsed);
            if (!moving.IsCompleted) { CallLog.Write(step + " skipped"); return; }
            moving = Task.Run(async () =>
            {
                try { CallLog.Write($"{step}: {await Within(phone.Move(call.Id), CancellationToken.None)}"); }
                catch (Exception ex) { CallLog.Write(step + " failed", ex); }
            });
        }

        private static void Quietly(Task task) => task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);

        // Windows call APIs can hang. Stop waiting after the limit or a disconnect.
        private async Task Within(Task task, CancellationToken token)
        {
            using (var done = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                bool finished = await Task.WhenAny(task, Task.Delay(limit, done.Token)) == task;
                done.Cancel();
                if (!finished) Quietly(task);
                token.ThrowIfCancellationRequested();
                if (!finished) throw new TimeoutException();
                await task;
            }
        }

        private async Task<T> Within<T>(Task<T> task, CancellationToken token)
        {
            await Within((Task)task, token);
            return await task;
        }

        public void Dispose() => Close(limit + TimeSpan.FromSeconds(1));

        // Releases the phone's calls. False when that took longer than the wait.
        internal bool Close(TimeSpan wait)
        {
            if (disposed) return true;
            disposed = true;
            session?.Cancel();
            // The work never waits for the UI thread, so this cannot deadlock.
            try { return work.Wait(wait); }
            catch (AggregateException) { return true; }
        }
    }
}
