using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DeskCaption.Audio;
using Xunit;

namespace DeskCaption.Tests
{
    /// Which speaker is listened to while calls, videos and headsets come and go. One look every 2 s, as in the app.
    public class LoopbackChoiceTests
    {
        readonly SpeakerChoice choice = new SpeakerChoice();
        readonly Dictionary<string, float> peaks = new Dictionary<string, float> { ["speakers"] = 0, ["headset"] = 0 };
        DateTime now = new DateTime(2026, 1, 1, 9, 0, 0, DateTimeKind.Utc);
        string standard = "speakers",
            chosen,
            current;
        int looksAtLevels;

        public LoopbackChoiceTests() => Open("speakers");

        void Open(string id)
        {
            current = id;
            choice.Opened(now);
        }

        IEnumerable<(string, float)> Levels()
        {
            looksAtLevels++;
            foreach (var p in peaks)
                yield return (p.Key, p.Value);
        }

        /// Looks several times and changes over whenever told to, as the app does. Returns the seconds until the first change, -1 = none.
        double Look(int times)
        {
            double changed = -1;
            for (int i = 1; i <= times; i++)
            {
                now = now.AddSeconds(2);
                var next = choice.Next(current, standard, chosen, Levels(), now);
                if (next == null)
                    continue;
                if (changed < 0)
                    changed = i * 2;
                Open(next);
            }
            return changed;
        }

        [Fact]
        public void Stays_on_the_default_speaker_while_nothing_else_plays()
        {
            Assert.Equal(-1, Look(10));
            peaks["speakers"] = 0.4f;
            Assert.Equal(-1, Look(10));
        }

        [Fact]
        public void A_call_on_the_headset_is_found_and_the_default_speaker_is_found_again_afterwards()
        {
            peaks["headset"] = 0.2f;
            Assert.Equal(6, Look(3)); // silent for more than 5 s
            Assert.Equal("headset", current);
            Assert.Equal(-1, Look(10));
            peaks["headset"] = 0;
            Assert.Equal(-1, Look(10)); // a pause in the call; nobody else plays
            peaks["speakers"] = 0.3f;
            Assert.Equal(4, Look(3));
            Assert.Equal("speakers", current);
        }

        [Fact]
        public void Two_playing_at_once_changes_nothing()
        {
            peaks["speakers"] = 0.1f;
            peaks["headset"] = 0.9f; // louder, but ours is not silent
            Assert.Equal(-1, Look(20));
        }

        [Fact]
        public void A_short_pause_or_a_short_sound_elsewhere_is_not_enough()
        {
            peaks["speakers"] = 0.3f;
            Look(3);
            peaks["speakers"] = 0;
            peaks["headset"] = 0.2f;
            Assert.Equal(-1, Look(2)); // 4 s of silence
            peaks["speakers"] = 0.3f;
            Assert.Equal(-1, Look(2));
            peaks["speakers"] = peaks["headset"] = 0;
            Look(5);
            for (int i = 0; i < 5; i++) // a chime now and then
            {
                peaks["headset"] = 0.5f;
                Assert.Equal(-1, Look(1));
                peaks["headset"] = 0;
                Assert.Equal(-1, Look(1));
            }
        }

        [Fact]
        public void Noise_below_hearing_does_not_count_as_playing()
        {
            peaks["headset"] = 0.002f;
            Assert.Equal(-1, Look(10));
            peaks["headset"] = 0.2f;
            peaks["speakers"] = 0.002f;
            Assert.True(Look(5) > 0);
        }

        [Fact]
        public void A_new_default_speaker_is_followed_at_once()
        {
            Look(1);
            peaks["speakers"] = 0.4f; // even while the old one still plays
            standard = "headset";
            Assert.Equal(2, Look(1));
            Assert.Equal("headset", current);
        }

        [Fact]
        public void The_default_speaker_goes_first_when_several_others_play()
        {
            peaks["monitor"] = 0.1f;
            Look(4);
            Assert.Equal("monitor", current);
            peaks["monitor"] = 0;
            peaks["headset"] = 0.9f;
            peaks["speakers"] = 0.1f; // the default one
            Assert.True(Look(5) > 0);
            Assert.Equal("speakers", current);
        }

        [Fact]
        public void A_speaker_the_user_picked_is_kept_whatever_else_plays()
        {
            chosen = "headset";
            Assert.Equal(2, Look(1)); // it was plugged in after the start
            Assert.Equal("headset", current);
            peaks["speakers"] = 0.5f;
            standard = "monitor";
            Assert.Equal(-1, Look(10));
            Assert.Equal(0, looksAtLevels); // not even asked for
        }

        [Fact]
        public void While_the_picked_speaker_is_unplugged_the_playing_one_is_used()
        {
            chosen = "headset";
            Look(1);
            chosen = null;
            peaks.Remove("headset");
            Open("speakers"); // what the app opens when the capture is lost
            peaks["monitor"] = 0.3f;
            Assert.Equal(6, Look(4));
            Assert.Equal("monitor", current);
            chosen = "headset"; // plugged in again
            Assert.Equal(2, Look(1));
            Assert.Equal("headset", current);
        }

        [Fact]
        public void Without_any_speaker_it_takes_the_first_that_comes()
        {
            Assert.Equal("headset", choice.Next(null, "headset", "headset", Levels(), now));
            Assert.Null(new SpeakerChoice().Next(null, "speakers", null, Levels(), now)); // the app opens the default one by itself
        }

        /// On a real PC, with or without speakers: sound or silence, frames keep coming, so a sentence can end.
        [Fact]
        public void Frames_come_without_gaps_even_when_nothing_plays()
        {
            var frames = new ConcurrentQueue<int>();
            using (var s = new LoopbackSource())
            {
                s.Frame += f => frames.Enqueue(f.Length);
                s.Start();
                s.Start(); // twice does no harm
                Assert.True(SpinWait.SpinUntil(() => frames.Count >= 5, 10_000));
                Assert.All(frames, n => Assert.Equal(AudioConverter.FrameSamples, n));
                s.Stop();
                int last = -1; // one may be on its way
                for (int i = 0; i < 10 && last != frames.Count; i++)
                {
                    last = frames.Count;
                    Thread.Sleep(400);
                }
                Assert.Equal(last, frames.Count);
            }
            Assert.InRange(LoopbackSource.Level("no such speaker"), 0, 0);
            Assert.All(LoopbackSource.Speakers(), d => Assert.False(string.IsNullOrEmpty(d.Key)));
        }
    }
}
