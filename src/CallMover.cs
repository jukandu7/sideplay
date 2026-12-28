using System;
using System.Collections.Generic;
using System.Linq;

namespace Sideplay
{
    // Decides when to ask Windows to play a call on this PC. A phone often starts a call on its
    // own speaker and ignores a request made while the call is still being set up.
    internal sealed class CallMover
    {
        private static readonly double[] Tries = { 0, 1, 2, 3.5, 5, 8 };

        private sealed class Track
        {
            internal TimeSpan First, Seen, From;
            internal TimeSpan? Here;
            internal bool Asked, Talks, Done;
            internal int Next;
            internal string Detail;
        }

        private readonly Dictionary<string, Track> tracks = new Dictionary<string, Track>();
        private readonly TimeSpan pace;

        internal CallMover(TimeSpan pace) { this.pace = pace; }

        private TimeSpan After(double steps) => TimeSpan.FromTicks((long)(pace.Ticks * steps));

        // The calls to ask for now. A ringing or held call is never among them.
        internal CallInfo[] Due(CallInfo[] calls, TimeSpan now)
        {
            var due = calls.Where(c => Ask(c, now)).ToArray();
            // Windows may reuse an ID, so an ended call is forgotten. A short gap in the list is not an end.
            foreach (var old in tracks.Where(t => now - t.Value.Seen > After(2)).ToArray())
            {
                tracks.Remove(old.Key);
                CallLog.Write($"call ended after {Seconds(old.Value.Seen - old.Value.First)}");
            }
            return due;
        }

        internal string Age(string id, TimeSpan now) => Seconds(tracks.TryGetValue(id, out var track) ? now - track.First : TimeSpan.Zero);

        private static string Seconds(TimeSpan time) => time.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";

        private bool Ask(CallInfo call, TimeSpan now)
        {
            if (!tracks.TryGetValue(call.Id, out var track)) tracks[call.Id] = track = new Track { First = now };
            track.Seen = now;
            if (track.Detail != call.Detail)
            {
                track.Detail = call.Detail;
                CallLog.Write($"call at {Age(call.Id, now)}: {call.Detail}");
            }
            if (call.Here)
            {
                // Apps can take a call back at once. After a while here, a move away is the user's choice.
                track.Here = track.Here ?? now;
                if (now - track.Here >= After(3)) track.Done = true;
                return false;
            }
            track.Here = null;
            if (track.Done || !call.Live) return false;
            // Some app calls stay "dialing" until they end, so both states get every try.
            if (!track.Asked || call.Talking && !track.Talks)
            {
                track.Asked = true;
                track.Talks = call.Talking;
                track.From = now;
                track.Next = 0;
            }
            if (track.Next == Tries.Length || now - track.From < After(Tries[track.Next])) return false;
            // After a slow check, ask once and not for every missed turn.
            while (track.Next < Tries.Length && now - track.From >= After(Tries[track.Next])) track.Next++;
            return true;
        }
    }
}
