using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Sideplay
{
    // Notes which steps of a slow start took long, for the step log. UI thread only.
    internal sealed class StartTimes
    {
        internal static readonly StartTimes App = new StartTimes();
        private static readonly TimeSpan Slow = TimeSpan.FromSeconds(.3);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<string> slow = new List<string>();
        private TimeSpan last;
        private bool done;

        // Call right after a step.
        internal void Step(string name) => Step(name, clock.Elapsed);

        internal void Step(string name, TimeSpan now)
        {
            if (done) return;
            if (now - last >= Slow) slow.Add(name + " " + Text(now - last));
            last = now;
        }

        internal string Finish() => Finish(clock.Elapsed);

        // The line for the log, or null when the start was quick or already noted.
        internal string Finish(TimeSpan now)
        {
            if (done) return null;
            Step("showing", now);
            done = true;
            return slow.Count == 0 ? null : "slow start, " + Text(now) + ": " + string.Join(", ", slow);
        }

        private static string Text(TimeSpan time) => time.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s";
    }
}
