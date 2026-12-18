using System;
using System.Collections.Generic;
using System.Linq;
using Overwatch.Api;
using Xunit;

namespace Overwatch.Tests
{
    [CollectionDefinition("api", DisableParallelization = true)] public sealed class ApiCollection { }

    [Collection("api")]
    public class SpeakTests
    {
        public SpeakTests() { ApiHub.Reset(); ApiHub.Available = true; }

        [Fact]
        public void Speak_reaches_the_sink_with_station_net_text_priority_and_display_time()
        {
            var sink = new FakeSink();
            Assert.True(OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Tactical, "Falcon one-one, Marshal: SEAD at Hotel five eight, push now", OverwatchPriority.High, "Marshal"));
            Assert.Equal(1, ApiHub.DrainSpeech(sink));
            var line = Assert.Single(sink.Lines);
            Assert.Equal(OverwatchStation.Command, line.Station);
            Assert.Equal(OverwatchNet.Tactical, line.Net);
            Assert.Equal("Marshal", line.Speaker);
            Assert.Equal(ApiMap.DirectorPriority(OverwatchPriority.High), line.Priority);
            Assert.False(line.Urgent);
            Assert.InRange(line.Display, 4f, 14f);
        }

        [Fact]
        public void Priorities_are_ordered_and_urgent_outranks_voice_replies()
        {
            int routine = ApiMap.DirectorPriority(OverwatchPriority.Routine), normal = ApiMap.DirectorPriority(OverwatchPriority.Normal),
                high = ApiMap.DirectorPriority(OverwatchPriority.High), urgent = ApiMap.DirectorPriority(OverwatchPriority.Urgent);
            Assert.True(routine < normal && normal < high && high < urgent);
            Assert.Equal(10, routine);          // chatter level: subject to reduced radio congestion
            Assert.True(urgent >= 90);          // ahead of every reply (voice replies are 60)
            Assert.True(ApiMap.IsUrgent(OverwatchPriority.Urgent));
            Assert.False(ApiMap.IsUrgent(OverwatchPriority.High));
        }

        [Fact]
        public void Speech_rank_follows_priority()
        {
            Assert.Equal(0, ApiMap.SpeechRank(ApiMap.DirectorPriority(OverwatchPriority.Routine)));
            Assert.Equal(2, ApiMap.SpeechRank(ApiMap.DirectorPriority(OverwatchPriority.Normal)));
            Assert.Equal(3, ApiMap.SpeechRank(ApiMap.DirectorPriority(OverwatchPriority.High)));
            Assert.Equal(4, ApiMap.SpeechRank(ApiMap.DirectorPriority(OverwatchPriority.Urgent)));
        }

        [Fact]
        public void Urgent_line_is_marked_urgent_so_it_clears_lower_queued_lines()
        {
            var sink = new FakeSink();
            OverwatchApi.Speak(OverwatchStation.Awacs, OverwatchNet.Command, "Nuclear launch detected", OverwatchPriority.Urgent);
            ApiHub.DrainSpeech(sink);
            Assert.True(sink.Lines[0].Urgent);
        }

        [Fact]
        public void Empty_text_and_unavailable_api_are_refused()
        {
            Assert.False(OverwatchApi.Speak(OverwatchStation.Awacs, OverwatchNet.Command, "  ", OverwatchPriority.Normal));
            ApiHub.Available = false;
            Assert.False(OverwatchApi.Speak(OverwatchStation.Awacs, OverwatchNet.Command, "hello", OverwatchPriority.Normal));
            Assert.False(OverwatchApi.IsAvailable);
        }

        [Fact]
        public void Lines_a_sink_declines_are_not_counted()
        {
            var sink = new FakeSink { Accept = false };
            OverwatchApi.Speak(OverwatchStation.Tower, OverwatchNet.Tower, "Cleared to land", OverwatchPriority.Normal);
            Assert.Equal(0, ApiHub.DrainSpeech(sink));
            Assert.Single(sink.Lines);
        }

        [Fact]
        public void Queue_is_bounded()
        {
            for (int i = 0; i < ApiHub.MaxQueued + 10; i++) OverwatchApi.Speak(OverwatchStation.Awacs, OverwatchNet.Command, "line " + i, OverwatchPriority.Normal);
            var sink = new FakeSink();
            ApiHub.DrainSpeech(sink);
            Assert.Equal(ApiHub.MaxQueued, sink.Lines.Count);
        }

        [Fact]
        public void Display_time_grows_with_words_within_bounds()
        {
            Assert.Equal(4f, ApiMap.DisplaySeconds("Copy"));
            Assert.Equal(14f, ApiMap.DisplaySeconds(string.Join(" ", new string[60].Select((_, i) => "w" + i))));
            Assert.True(ApiMap.DisplaySeconds("one two three four five six seven eight nine ten eleven twelve") > ApiMap.DisplaySeconds("one two three four five six seven"));
        }
    }

    public class VoicePickTests
    {
        static readonly string[] Voices = { "Microsoft David", "Microsoft Zira", "Microsoft Mark" };

        [Fact]
        public void Fnv1a_matches_published_vectors()
        {
            Assert.Equal(0x811C9DC5u, ApiMap.Fnv1a32(""));
            Assert.Equal(0xE40C292Cu, ApiMap.Fnv1a32("a"));
            Assert.Equal(0xBF9CF968u, ApiMap.Fnv1a32("foobar"));
        }

        [Fact]
        public void Voice_for_a_callsign_is_stable_and_case_insensitive()
        {
            string first = ApiMap.PickVoice("Marshal", Voices);
            for (int i = 0; i < 5; i++) Assert.Equal(first, ApiMap.PickVoice("Marshal", Voices));
            Assert.Equal(first, ApiMap.PickVoice("MARSHAL", Voices));
            Assert.Equal(first, ApiMap.PickVoice("marshal", Voices));
        }

        [Fact]
        public void Voice_index_is_hash_modulo_count()
        {
            foreach (string callsign in new[] { "Marshal", "Falcon", "Hammer", "Overwatch", "Tower" })
                Assert.Equal(Voices[(int)(ApiMap.Fnv1a32(callsign.ToUpperInvariant()) % 3u)], ApiMap.PickVoice(callsign, Voices));
        }

        [Fact]
        public void Different_callsigns_spread_over_the_voices()
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < 40; i++) seen.Add(ApiMap.PickVoice("Callsign " + i, Voices));
            Assert.Equal(Voices.Length, seen.Count);
        }

        [Fact]
        public void No_voices_gives_null() { Assert.Null(ApiMap.PickVoice("Marshal", new string[0])); Assert.Null(ApiMap.PickVoice("Marshal", null)); }

        [Fact]
        public void Voice_list_config_parses_commas_and_blanks()
        {
            Assert.Equal(new[] { "Microsoft David", "Zira" }, ApiMap.ParseList(" Microsoft David , ,Zira,"));
            Assert.Empty(ApiMap.ParseList(""));
        }
    }

    [Collection("api")]
    public class TranscriptTests
    {
        public TranscriptTests() { ApiHub.Reset(); }
        static OverwatchTranscript T(string text = "Marshal, sitrep") => new OverwatchTranscript { Text = text, Net = OverwatchNet.Command, Station = OverwatchStation.Command, AddressedTo = "Marshal" };

        [Fact]
        public void No_subscriber_means_unhandled_for_both_hooks()
        {
            Assert.False(ApiHub.Hear(T()));
            Assert.False(ApiHub.Unmatch(T()));
        }

        [Fact]
        public void Heard_handled_stops_the_chain_and_wins()
        {
            var calls = new List<string>();
            OverwatchApi.TranscriptHeard += t => { calls.Add("a"); return false; };
            OverwatchApi.TranscriptHeard += t => { calls.Add("b"); return true; };
            OverwatchApi.TranscriptHeard += t => { calls.Add("c"); return true; };
            Assert.True(ApiHub.Hear(T()));
            Assert.Equal(new[] { "a", "b" }, calls);
        }

        [Fact]
        public void Heard_unhandled_falls_through_then_unmatched_can_claim_late()
        {
            // The director calls Heard first; only when nobody claims and OVERWATCH finds no match does it call Unmatched.
            var order = new List<string>();
            OverwatchApi.TranscriptHeard += t => { order.Add("heard:" + t.Text); return false; };
            OverwatchApi.TranscriptUnmatched += t => { order.Add("unmatched:" + t.Text); return true; };
            Assert.False(ApiHub.Hear(T("tanks to K five")));
            Assert.True(ApiHub.Unmatch(T("tanks to K five")));
            Assert.Equal(new[] { "heard:tanks to K five", "unmatched:tanks to K five" }, order);
        }

        [Fact]
        public void Unmatched_with_no_claim_lets_overwatch_answer()
        {
            OverwatchApi.TranscriptUnmatched += t => false;
            Assert.False(ApiHub.Unmatch(T()));
        }

        [Fact]
        public void Heard_claim_means_unmatched_is_never_needed()
        {
            int unmatchedCalls = 0;
            OverwatchApi.TranscriptHeard += t => true;
            OverwatchApi.TranscriptUnmatched += t => { unmatchedCalls++; return true; };
            Assert.True(ApiHub.Hear(T()));      // director returns here
            Assert.Equal(0, unmatchedCalls);
        }

        [Fact]
        public void Subscribers_are_called_in_subscription_order_and_a_thrower_is_skipped()
        {
            var calls = new List<string>(); Exception seen = null; ApiHub.OnError = e => seen = e;
            OverwatchApi.TranscriptUnmatched += t => { calls.Add("first"); throw new InvalidOperationException("boom"); };
            OverwatchApi.TranscriptUnmatched += t => { calls.Add("second"); return true; };
            Assert.True(ApiHub.Unmatch(T()));
            Assert.Equal(new[] { "first", "second" }, calls);
            Assert.IsType<InvalidOperationException>(seen);
            ApiHub.OnError = null;
        }

        [Fact]
        public void Handler_can_be_removed()
        {
            TranscriptHandler h = t => true;
            OverwatchApi.TranscriptHeard += h;
            OverwatchApi.TranscriptHeard -= h;
            Assert.False(ApiHub.Hear(T()));
        }
    }

    [Collection("api")]
    public class AuthorityTests
    {
        [Fact]
        public void External_authority_defaults_off_config_default_applies_until_a_caller_sets_it()
        {
            ApiHub.Reset(); ApiHub.SetExternalAuthority(false);
            typeof(ApiHub).GetField("_externalSet", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).SetValue(null, false);
            Assert.False(OverwatchApi.ExternalAuthority);
            ApiHub.ApplyConfigDefault(true);
            Assert.True(OverwatchApi.ExternalAuthority);
            OverwatchApi.SetExternalAuthority(false);
            ApiHub.ApplyConfigDefault(true);              // a later config read never overrides the caller
            Assert.False(OverwatchApi.ExternalAuthority);
            OverwatchApi.SetExternalAuthority(true);
            Assert.True(OverwatchApi.ExternalAuthority);
            OverwatchApi.SetExternalAuthority(false);
        }
    }
}
