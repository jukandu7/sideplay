using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Sideplay
{
    // Simulated phone sound. Never touches the real volume mixer.
    internal static class SoundTests
    {
        private static void Require(bool condition, string label)
        {
            if (!condition) throw new Exception("Phone sound test failed: " + label);
        }

        private static async Task Until(Func<bool> ready, string label)
        {
            for (int i = 0; !ready() && i < 300; i++) await Task.Delay(10);
            Require(ready(), "timed out: " + label);
        }

        private sealed class FakeNote : MuteNote
        {
            private volatile bool left;
            internal override bool Left { get => left; set => left = value; }
        }

        private sealed class FakeSound : IPhoneSound, IMixerEntry
        {
            internal volatile bool On, Stuck, Curable = true, Broken, NoEntry;
            private volatile bool muted;
            internal volatile int Mutes;
            // Its level rises while still muted, once freed.
            internal volatile bool Rises;
            internal long Longest;
            // Frees only with a mute this long.
            internal int Needs;
            private readonly Stopwatch held = new Stopwatch();
            public bool Streams() => Broken ? throw new InvalidOperationException("Simulated") : On;
            public float Level() => On && (muted ? Rises && held.ElapsedMilliseconds >= Needs : !Stuck) ? .4f : 0;
            internal volatile int Looks;
            public IMixerEntry Entry() { Looks++; return NoEntry ? null : this; }
            public string Seen => "nothing";
            public bool Muted
            {
                get => muted;
                set { if (value) { Mutes++; held.Restart(); } else if (muted) Longest = Math.Max(Longest, held.ElapsedMilliseconds); if (value) { } else if (muted && Curable && held.ElapsedMilliseconds >= Needs) Stuck = false; muted = value; }
            }
            internal void UserMutes() => muted = true;
        }

        internal static async Task Run()
        {
            CheckWatch();
            await CheckGuard();
        }

        private static void CheckWatch()
        {
            TimeSpan At(double s) => TimeSpan.FromSeconds(s);
            StreamWatch New() => new StreamWatch(At(1), At(.6), At(.4), 3);
            int Tries(StreamWatch w, double from, double to, Func<double, float> level, bool streams = true, bool call = false) =>
                Enumerable.Range(0, (int)((to - from) * 10)).Count(i => w.Stuck(streams, level(from + i * .1), call, At(from + i * .1)));
            Require(Tries(New(), 0, 20, t => 0, streams: false) == 0, "a quiet phone is left alone");
            Require(Tries(New(), 0, 20, t => t > .8 ? .3f : 0) == 0, "a normal start is left alone");
            Require(Tries(New(), 0, .95, t => 0) == 0 && Tries(New(), 0, 1.25, t => 0) == 1, "stuck after the wait");
            Require(Tries(New(), 0, 60, t => 0) == 3, "a few tries, then stop");
            Require(Tries(New(), 0, 60, t => 0, call: true) == 0, "nothing during a call");
            var paused = New();
            Require(Tries(paused, 0, 60, t => t < 5 ? .3f : 0) == 0, "a pause is no fault");
            Tries(paused, 60, 61, t => 0, streams: false);
            Require(Tries(paused, 61, 62.25, t => 0) == 1, "the next stream is checked again");
            var talked = New();
            Tries(talked, 0, 5, t => .3f);
            Tries(talked, 5, 15, t => 0, call: true);
            Require(Tries(talked, 15, 15.85, t => 0) == 1 && talked.Called, "checked again, sooner, after a call");
            Tries(talked, 16, 17, t => 0, streams: false);
            Require(Tries(talked, 17, 17.85, t => 0) == 1, "still sooner while no sound came since the call");
            Tries(talked, 18, 19, t => .3f);
            Tries(talked, 19, 20, t => 0, streams: false);
            Require(!talked.Called && Tries(talked, 20, 20.85, t => 0) == 0, "the usual wait once sound came");
            var timed = New();
            Tries(timed, 5, 5.95, t => 0);
            Require(timed.Waiting && timed.Began == At(5), "a silent start is watched closely");
            Tries(timed, 6, 30, t => 0);
            Require(!timed.Waiting && timed.Tries == 3 && timed.Began == At(5), "no close watch after the last try");
            // Without a mixer entry nothing is tried: quick looks, then slow ones, and no try is used up.
            var missing = New();
            int looks = 0;
            bool fast = false;
            for (int i = 0; i < 100; i++)
                if (missing.Stuck(true, 0, false, At(i * .1))) { missing.Missed(); looks++; }
                else if (i > 40) fast |= missing.Waiting;
            Require(looks >= 5 && looks <= 8 && !fast && missing.Tries == 0 && missing.Began == At(0), "slower looks for a missing entry");
            Require(missing.Found() == looks && missing.Found() == 0 && Tries(missing, 10, 60, t => 0) == 3, "all tries are left once the entry is there");
            missing.Stuck(false, 0, false, At(60));
            missing.Stuck(true, 0, false, At(61));
            Require(missing.Waiting && missing.Began == At(61), "the next stream starts fresh");
            const string input = "{0.0.1.00000000}.{11111111-2222-3333-4444-555555555555}";
            Require(PhoneSound.Belongs("a|b%b{11111111-2222-3333-4444-555555555555}", input) && !PhoneSound.Belongs("a|b%b{99999999-2222-3333-4444-555555555555}", input) &&
                !PhoneSound.Belongs(null, input) && !PhoneSound.Belongs("anything", "") , "only the phone's own mixer entry");
            Console.WriteLine("Simulated stuck, slow, paused and quiet phone streams passed.");
        }

        private static SoundGuard Guard(FakeSound sound, MuteNote note, Func<bool> call = null, double hush = .05) =>
            new SoundGuard(call ?? (() => false), id => Task.FromResult<IPhoneSound>(sound), note)
            { Patience = TimeSpan.FromMilliseconds(80), Again = TimeSpan.FromMilliseconds(80), AfterCall = TimeSpan.FromMilliseconds(80), Close = TimeSpan.FromMilliseconds(5), ShortHush = TimeSpan.FromSeconds(hush), Hush = TimeSpan.FromSeconds(hush), Step = TimeSpan.FromMilliseconds(5) };

        private static async Task CheckGuard()
        {
            var note = new FakeNote();
            var sound = new FakeSound();
            using (var guard = Guard(sound, note))
            {
                guard.Follow("a");
                await Task.Delay(150);
                Require(sound.Mutes == 0, "nothing while the phone is quiet");
                sound.Stuck = sound.On = true;
                await Until(() => sound.Mutes == 1 && !sound.Muted && sound.Level() > 0, "free the sound");
                await Task.Delay(200);
                Require(sound.Mutes == 1 && !note.Left, "once is enough");
                sound.On = false; await Task.Delay(50);
                sound.Curable = false; sound.Stuck = sound.On = true;
                await Task.Delay(1200);
                Require(sound.Mutes == 1 + SoundGuard.MostTries && !sound.Muted, "give up after a few tries, unmuted");
                sound.On = false; await Task.Delay(50);
                sound.UserMutes(); sound.On = true; await Task.Delay(300);
                Require(sound.Muted && sound.Mutes == 1 + SoundGuard.MostTries, "a phone the user muted stays muted");
                guard.Follow(null); await Task.Delay(50);
            }

            sound = new FakeSound { On = true, Stuck = true, Needs = 200 };
            using (var guard = new SoundGuard(() => false, id => Task.FromResult<IPhoneSound>(sound), note) { Patience = TimeSpan.FromMilliseconds(80),
                Again = TimeSpan.FromMilliseconds(80), AfterCall = TimeSpan.FromMilliseconds(80), Close = TimeSpan.FromMilliseconds(5), ShortHush = TimeSpan.FromMilliseconds(20), Hush = TimeSpan.FromMilliseconds(260), Step = TimeSpan.FromMilliseconds(5) })
            {
                guard.Follow("a");
                await Until(() => !sound.Stuck && !sound.Muted, "a longer second try");
                await Task.Delay(200);
                Require(sound.Mutes == 2, "a short try, then a long one");
            }

            // After a call the first try is a long one, and it ends as soon as sound comes.
            foreach (bool rises in new[] { false, true })
            {
                bool call = true;
                sound = new FakeSound { On = true, Stuck = true, Needs = 100, Rises = rises };
                using (var guard = Guard(sound, note, () => call))
                {
                    guard.ShortHush = TimeSpan.FromMilliseconds(20);
                    guard.Hush = TimeSpan.FromMilliseconds(rises ? 5000 : 200);
                    guard.Follow("a"); await Task.Delay(100);
                    call = false;
                    await Until(() => !sound.Stuck && !sound.Muted, "freed after a call");
                    await Task.Delay(200);
                    Require(sound.Mutes == 1 && !note.Left && (!rises || sound.Longest < 2000), "one long try after a call, ended early by sound");
                }
            }

            bool rings = false;
            sound = new FakeSound { On = true, Stuck = true };
            using (var guard = Guard(sound, note, () => rings, 30))
            {
                guard.Follow("a");
                await Until(() => sound.Muted, "muted before a call");
                rings = true;
                await Until(() => !sound.Muted && !note.Left, "a call ends the mute");
                Require(sound.Longest < 5000, "a call ends the mute at once");
            }

            sound = new FakeSound { On = true, Stuck = true, NoEntry = true };
            using (var guard = Guard(sound, note))
            {
                guard.Follow("a"); await Task.Delay(200);
                sound.Broken = true; await Task.Delay(50);
                Require(sound.Mutes == 0, "a missing entry or failing device is harmless");
            }

            // The entry comes late, after more looks than there are tries. The first mute is still the short one.
            sound = new FakeSound { On = true, Stuck = true, NoEntry = true };
            using (var guard = Guard(sound, note))
            {
                guard.Slow = TimeSpan.FromMilliseconds(40);
                guard.Hush = TimeSpan.FromSeconds(30);
                guard.Follow("a");
                await Until(() => sound.Looks > SoundGuard.MostTries + 2, "keep looking for the entry");
                Require(sound.Mutes == 0, "nothing to mute yet");
                sound.NoEntry = false;
                await Until(() => !sound.Stuck && !sound.Muted, "freed once the entry is there");
                Require(sound.Mutes == 1 && !note.Left, "one short try");
            }

            // The phone stops before its entry appears. The next stream is checked as usual.
            sound = new FakeSound { On = true, Stuck = true, NoEntry = true };
            using (var guard = Guard(sound, note))
            {
                guard.Slow = TimeSpan.FromMilliseconds(40);
                guard.Follow("a");
                await Until(() => sound.Looks > 1, "look for the entry");
                sound.On = false; await Task.Delay(100);
                int seen = sound.Looks;
                await Task.Delay(200);
                Require(sound.Looks == seen && sound.Mutes == 0, "no looks once the phone stops");
                sound.NoEntry = false; sound.On = true;
                await Until(() => !sound.Stuck && !sound.Muted, "the next stream is freed");
                Require(sound.Mutes == 1, "one try for the next stream");
            }

            sound = new FakeSound { On = true, Stuck = true };
            using (var guard = Guard(sound, note, () => true))
            {
                guard.Follow("a"); await Task.Delay(250);
                Require(sound.Mutes == 0, "nothing during a call");
            }

            sound = new FakeSound { On = true, Stuck = true };
            var closing = Guard(sound, note, hush: 30);
            closing.Follow("a");
            await Until(() => sound.Muted && note.Left, "muted");
            var clock = Stopwatch.StartNew();
            closing.Dispose();
            Require(!sound.Muted && !note.Left && clock.ElapsedMilliseconds < 1000, "closing in the middle unmutes first");

            sound = new FakeSound();
            sound.UserMutes(); note.Left = true;
            using (var guard = Guard(sound, note))
            {
                guard.Follow("a");
                await Until(() => !sound.Muted && !note.Left, "undo a mute left by a crash");
            }

            const string key = @"Software\Sideplay.Check.Note";
            var real = new MuteNote(key);
            try
            {
                Require(!real.Left, "no note"); real.Left = true;
                Require(new MuteNote(key).Left, "kept for the next start"); real.Left = false;
                Require(!new MuteNote(key).Left, "cleared");
            }
            finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(key, false); }
            Console.WriteLine("Simulated freeing of stuck phone sound, late mixer entry, user mute, calls, closing and crash passed.");
        }
    }
}
