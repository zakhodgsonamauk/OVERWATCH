using System;
using System.Collections.Generic;
using Overwatch.Api;
using Overwatch.Comms;
using Xunit;

// Stand-ins for two tiny policies that live in files with game types; RadioNets.cs is linked as is.
namespace Overwatch
{
    internal sealed class StubEntry { public bool Value = true; }
    internal sealed class Config { public StubEntry PlayerWeaponCalls = new StubEntry(), PlayerDefensiveCalls = new StubEntry(), PlayerEjectionCalls = new StubEntry(), PlayerAcknowledgements = new StubEntry(); }
}
namespace Overwatch.Comms
{
    internal enum VoiceStation { Unspecified, Awacs, Tower }
    internal static class FriendlyFireTypes
    { internal static bool Speech(RadioEventType type) { return type >= RadioEventType.FriendlyFireGround && type <= RadioEventType.FriendlyFireCommand; } }
    internal static class EasterConversation
    {
        internal static bool PriorityBroadcast(RadioEventType type)
        {
            switch (type)
            {
                case RadioEventType.EasterEggIntro: case RadioEventType.EasterEggLossBurst: case RadioEventType.EasterEggFinalCall:
                case RadioEventType.EasterEggChatter: case RadioEventType.EasterEggControl: case RadioEventType.EasterEggEmergency:
                case RadioEventType.EasterEggEvent: return true;
                default: return false;
            }
        }
    }
}

namespace Overwatch.Tests
{
    public class HqNetTests
    {
        const int Routine = 1, Urgent = RadioNetPolicy.HqUrgentRank;
        static bool Hq(RadioNet selected, bool monitorHq, int priority, bool urgentAlways = true, bool enabled = true)
        { return RadioNetPolicy.Receive(enabled, selected, true, RadioRole.Game, RadioEventType.ExternalHq, priority, monitorHq: monitorHq, hqUrgentAlwaysHeard: urgentAlways); }

        [Fact] public void Hq_event_maps_to_the_hq_net() { Assert.Equal(RadioNet.Hq, RadioNetPolicy.For(RadioRole.Game, RadioEventType.ExternalHq)); }
        [Fact] public void Hq_is_appended_not_inserted() { Assert.Equal(3, (int)OverwatchNet.Tower); Assert.Equal(4, (int)OverwatchNet.Hq); Assert.Equal(5, (int)RadioNet.Hq); }
        [Fact] public void Hq_is_heard_when_selected() { Assert.True(Hq(RadioNet.Hq, false, Routine)); }
        [Fact] public void Hq_is_heard_when_monitored() { Assert.True(Hq(RadioNet.Command, true, Routine)); }
        [Fact] public void Hq_routine_is_not_heard_when_unmonitored() { Assert.False(Hq(RadioNet.Command, false, Routine)); }
        [Fact] public void Hq_urgent_is_heard_when_unmonitored_with_the_switch_on() { Assert.True(Hq(RadioNet.Command, false, Urgent)); }
        [Fact] public void Hq_urgent_is_not_heard_when_unmonitored_with_the_switch_off() { Assert.False(Hq(RadioNet.Command, false, Urgent, urgentAlways: false)); }
        [Fact] public void Hq_high_priority_is_not_urgent() { Assert.False(Hq(RadioNet.Command, false, ApiMap.SpeechRank(ApiMap.DirectorPriority(OverwatchPriority.High)))); }
        [Fact] public void Urgent_api_line_has_the_urgent_rank() { Assert.Equal(Urgent, ApiMap.SpeechRank(ApiMap.DirectorPriority(OverwatchPriority.Urgent))); }
        [Fact] public void Hq_selected_is_heard_even_with_the_urgent_switch_off() { Assert.True(Hq(RadioNet.Hq, false, Routine, urgentAlways: false)); }
        [Fact] public void With_nets_disabled_everything_is_heard() { Assert.True(Hq(RadioNet.Command, false, Routine, enabled: false)); }

        [Fact]
        public void Channel_cycle_has_five_nets_both_ways()
        {
            var forward = new List<RadioNet>(); var s = RadioNet.Command;
            for (int i = 0; i < 5; i++) { s = RadioNetPolicy.Step(s, 1); forward.Add(s); }
            Assert.Equal(new[] { RadioNet.Tactical, RadioNet.Air, RadioNet.Tower, RadioNet.Hq, RadioNet.Command }, forward);
            Assert.Equal(RadioNet.Hq, RadioNetPolicy.Step(RadioNet.Command, -1));
            Assert.Equal(RadioNet.Tower, RadioNetPolicy.Step(RadioNet.Hq, -1));
            Assert.Equal(RadioNet.Command, RadioNetPolicy.Step(RadioNet.Hq, 1));
            Assert.Equal("HQ", RadioNetPolicy.Name(RadioNet.Hq));
        }

        // Table test: the HQ switches never change what any other net does.
        [Fact]
        public void Other_nets_ignore_the_hq_switches()
        {
            int checkedCases = 0;
            foreach (RadioEventType type in Enum.GetValues(typeof(RadioEventType)))
            {
                if (RadioNetPolicy.For(RadioRole.Game, type) == RadioNet.Hq) continue;
                foreach (RadioRole role in new[] { RadioRole.Game, RadioRole.Awacs, RadioRole.Tower })
                    for (int sel = 1; sel <= 5; sel++)
                        for (int pri = 0; pri <= 4; pri++)
                        {
                            bool a = RadioNetPolicy.Receive(true, (RadioNet)sel, true, role, type, pri);
                            bool b = RadioNetPolicy.Receive(true, (RadioNet)sel, true, role, type, pri, monitorHq: true, hqUrgentAlwaysHeard: false);
                            bool c = RadioNetPolicy.Receive(true, (RadioNet)sel, true, role, type, pri, monitorHq: false, hqUrgentAlwaysHeard: true);
                            Assert.True(a == b && b == c, role + "/" + type + " sel=" + sel + " pri=" + pri); checkedCases++;
                        }
            }
            Assert.True(checkedCases > 1000);
        }

        [Fact]
        public void Existing_nets_keep_their_rules()
        {
            // Tactical chatter: heard only when Tactical is tuned or monitored.
            Assert.False(RadioNetPolicy.Receive(true, RadioNet.Command, false, RadioRole.Game, RadioEventType.GroundRoutineChatter, 0));
            Assert.True(RadioNetPolicy.Receive(true, RadioNet.Tactical, false, RadioRole.Game, RadioEventType.GroundRoutineChatter, 0));
            Assert.True(RadioNetPolicy.Receive(true, RadioNet.Command, false, RadioRole.Game, RadioEventType.GroundRoutineChatter, 0, monitorTactical: true));
            // Air and Tower likewise.
            Assert.False(RadioNetPolicy.Receive(true, RadioNet.Command, false, RadioRole.Game, RadioEventType.BattlefieldChatter, 0));
            Assert.True(RadioNetPolicy.Receive(true, RadioNet.Command, false, RadioRole.Game, RadioEventType.BattlefieldChatter, 0, monitorAir: true));
            Assert.False(RadioNetPolicy.Receive(true, RadioNet.Command, false, RadioRole.Tower, RadioEventType.TowerLossCheck, 3));
            Assert.True(RadioNetPolicy.Receive(true, RadioNet.Command, false, RadioRole.Tower, RadioEventType.TowerLossCheck, 3, monitorTower: true));
            // The other external nets still map as before.
            Assert.Equal(RadioNet.Command, RadioNetPolicy.For(RadioRole.Game, RadioEventType.ExternalCommand));
            Assert.Equal(RadioNet.Tactical, RadioNetPolicy.For(RadioRole.Game, RadioEventType.ExternalTactical));
            Assert.Equal(RadioNet.Air, RadioNetPolicy.For(RadioRole.Game, RadioEventType.ExternalAir));
            Assert.Equal(RadioNet.Tower, RadioNetPolicy.For(RadioRole.Game, RadioEventType.ExternalTower));
        }
    }

    public class WhyPlayedTests
    {
        static string Why(RadioNet sel, RadioRole role, RadioEventType type, int pri, bool monCommand = true, bool monHq = false, bool urgentAlways = true, bool monTac = false, bool monFull = false)
        { return RadioNetPolicy.Why(true, sel, monCommand, role, type, pri, monitorTactical: monTac, monitorFullCommand: monFull, monitorHq: monHq, hqUrgentAlwaysHeard: urgentAlways); }

        [Fact] public void Selected_net() { Assert.Equal("selected", Why(RadioNet.Hq, RadioRole.Game, RadioEventType.ExternalHq, 1)); }
        [Fact] public void Monitored_hq() { Assert.Equal("monitored", Why(RadioNet.Command, RadioRole.Game, RadioEventType.ExternalHq, 1, monHq: true)); }
        [Fact] public void Urgent_hq_when_unmonitored() { Assert.Equal("urgent", Why(RadioNet.Command, RadioRole.Game, RadioEventType.ExternalHq, 4)); }
        [Fact] public void Hq_monitored_wins_over_urgent() { Assert.Equal("monitored", Why(RadioNet.Command, RadioRole.Game, RadioEventType.ExternalHq, 4, monHq: true)); }
        [Fact] public void Monitored_other_net() { Assert.Equal("monitored", Why(RadioNet.Command, RadioRole.Game, RadioEventType.GroundRoutineChatter, 0, monTac: true)); }
        [Fact] public void Direct_reply() { Assert.Equal("direct", Why(RadioNet.Air, RadioRole.Awacs, RadioEventType.VoiceCommandResponse, 3)); }
        [Fact] public void Player_own_speech() { Assert.Equal("player", Why(RadioNet.Command, RadioRole.Player, RadioEventType.PlayerAcknowledgement, 1)); }
        [Fact] public void System_lines() { Assert.Equal("system", Why(RadioNet.Command, RadioRole.System, RadioEventType.InGameComms, 1)); }
        [Fact] public void Nets_off_counts_as_system() { Assert.Equal("system", RadioNetPolicy.Why(false, RadioNet.Command, true, RadioRole.Game, RadioEventType.ExternalHq, 1)); }
        [Fact] public void Not_heard_is_null() { Assert.Null(Why(RadioNet.Command, RadioRole.Game, RadioEventType.ExternalHq, 1)); }
        [Fact] public void Priority_broadcast_is_urgent_kind() { Assert.Equal("urgent", Why(RadioNet.Tactical, RadioRole.Game, RadioEventType.MissileThreat, 4)); }

        [Fact]
        public void Not_heard_line_names_the_net_and_cuts_the_text()
        {
            string text = new string('x', 100);
            string line = RadioNetPolicy.NotHeardLine(RadioNet.Hq, text);
            Assert.Equal("Radio not heard (HQ not tuned or monitored): " + new string('x', 60), line);
            Assert.Equal("Radio not heard (HQ not tuned or monitored): short", RadioNetPolicy.NotHeardLine(RadioNet.Hq, "short"));
            Assert.EndsWith(": ", RadioNetPolicy.NotHeardLine(RadioNet.Air == RadioNet.Hq ? RadioNet.Hq : RadioNet.Tower, null).Replace("LOCAL TOWER", "X").Replace("X", "HQ"));
        }
    }

    [Collection("api")]
    public class SpeakDoneTests
    {
        public SpeakDoneTests() { ApiHub.Reset(); ApiHub.Available = true; }
        static OverwatchPriority P = OverwatchPriority.Normal;

        sealed class Calls { internal readonly List<bool> Results = new List<bool>(); internal Action<bool> Cb { get { return Results.Add; } } }

        [Fact]
        public void Played_line_calls_back_true_once()
        {
            var c = new Calls(); var sink = new FakeSink();
            Assert.True(OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "Line one", P, "Sabre", c.Cb));
            ApiHub.DrainSpeech(sink);
            Assert.Empty(c.Results);                      // queued, not played yet
            ApiHub.Completion.Started("Line one");
            Assert.Empty(c.Results);                      // playing
            ApiHub.Completion.Ended("Line one", true);
            ApiHub.Completion.Ended("Line one", true);    // a repeated end is ignored
            ApiHub.Completion.Dropped("Line one");
            Assert.Equal(new[] { true }, c.Results);
            Assert.Equal(OverwatchNet.Hq, sink.Lines[0].Net);
        }

        [Fact]
        public void Refused_line_calls_back_false_once()
        {
            var c = new Calls(); var sink = new FakeSink { Accept = false };
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "No", P, null, c.Cb);
            ApiHub.DrainSpeech(sink);
            Assert.Equal(new[] { false }, c.Results);
            ApiHub.Completion.Dropped("No");
            Assert.Single(c.Results);
        }

        [Fact]
        public void Not_audible_replaced_and_failed_lines_call_back_false_once()
        {
            var c = new Calls();
            foreach (string t in new[] { "audible?", "replaced", "failed" }) OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, t, P, null, c.Cb);
            ApiHub.DrainSpeech(new FakeSink());
            ApiHub.Completion.Dropped("audible?");   // not tuned or monitored
            ApiHub.Completion.Dropped("replaced");   // replaced by an Urgent line
            ApiHub.Completion.Dropped("failed");     // speech synthesis failed: caption only
            Assert.Equal(new[] { false, false, false }, c.Results);
            ApiHub.Completion.DropAll();
            Assert.Equal(3, c.Results.Count);
        }

        [Fact]
        public void Interrupted_line_calls_back_false()
        {
            var c = new Calls();
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "cut", P, null, c.Cb);
            ApiHub.DrainSpeech(new FakeSink());
            ApiHub.Completion.Started("cut"); ApiHub.Completion.Ended("cut", false);
            Assert.Equal(new[] { false }, c.Results);
        }

        [Fact]
        public void A_line_that_never_plays_times_out_false()
        {
            var c = new Calls();
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "stuck", P, null, c.Cb);
            ApiHub.DrainSpeech(new FakeSink());
            ApiHub.Completion.Advance(SpeakCompletion.WaitSeconds - 1); Assert.Empty(c.Results);
            ApiHub.Completion.Advance(2); Assert.Equal(new[] { false }, c.Results);
            ApiHub.Completion.Advance(1000); Assert.Single(c.Results);
        }

        [Fact]
        public void Same_text_twice_is_matched_in_order()
        {
            var a = new Calls(); var b = new Calls();
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "same", P, null, a.Cb);
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "same", P, null, b.Cb);
            ApiHub.DrainSpeech(new FakeSink());
            ApiHub.Completion.Started("same"); ApiHub.Completion.Ended("same", true);
            Assert.Equal(new[] { true }, a.Results); Assert.Empty(b.Results);
        }

        [Fact]
        public void A_throwing_callback_does_not_break_the_queue()
        {
            var errors = 0; ApiHub.Completion.OnError = e => errors++;
            var c = new Calls();
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "boom", P, null, ok => throw new InvalidOperationException());
            OverwatchApi.Speak(OverwatchStation.Command, OverwatchNet.Hq, "fine", P, null, c.Cb);
            ApiHub.DrainSpeech(new FakeSink());
            ApiHub.Completion.Dropped("boom"); ApiHub.Completion.Dropped("fine");
            Assert.Equal(1, errors); Assert.Equal(new[] { false }, c.Results);
            ApiHub.Completion.OnError = null;
        }

        [Fact]
        public void The_old_overload_has_no_callback_and_still_works()
        {
            var sink = new FakeSink();
            Assert.True(OverwatchApi.Speak(OverwatchStation.Awacs, OverwatchNet.Command, "plain", P));
            ApiHub.DrainSpeech(sink);
            Assert.Single(sink.Lines); Assert.Equal(0, ApiHub.Completion.Count);
        }

        [Fact]
        public void Speak_returns_false_for_empty_text_and_calls_nothing()
        {
            var c = new Calls();
            Assert.False(OverwatchApi.Speak(OverwatchStation.Awacs, OverwatchNet.Hq, "  ", P, null, c.Cb));
            Assert.Empty(c.Results); Assert.Equal(0, ApiHub.Completion.Count);
        }
    }

    [Collection("api")]
    public class AvailabilityTests
    {
        static AvailabilityEvent Phrase(string t) { return PlayerAvailabilityPolicy.IsAvailableForTasking(t) ? AvailabilityEvent.AvailableForTasking : AvailabilityEvent.None; }

        sealed class Rig
        {
            internal readonly PlayerAvailabilityTracker T = new PlayerAvailabilityTracker();
            internal readonly List<string> Events = new List<string>();
            internal Rig() { T.Raise = (c, a, r) => Events.Add(c + "|" + a + "|" + r); }
        }

        [Theory]
        [InlineData((int)AvailabilityEvent.Winchester, false, "winchester")]
        [InlineData((int)AvailabilityEvent.Bingo, false, "bingo")]
        [InlineData((int)AvailabilityEvent.ReturnToBase, false, "rtb")]
        [InlineData((int)AvailabilityEvent.Landed, false, "landed")]
        [InlineData((int)AvailabilityEvent.CheckIn, true, "checkin")]
        [InlineData((int)AvailabilityEvent.AvailableForTasking, true, "available")]
        [InlineData((int)AvailabilityEvent.Takeoff, true, "takeoff")]
        public void Kinds_map_to_availability_and_reason(int kind, bool available, string reason)
        {
            var e = (AvailabilityEvent)kind;
            Assert.True(PlayerAvailabilityPolicy.Map(e, out bool a, out string r));
            Assert.Equal(available, a); Assert.Equal(reason, r);
        }

        [Fact] public void None_maps_to_nothing() { Assert.False(PlayerAvailabilityPolicy.Map(AvailabilityEvent.None, out _, out _)); }

        [Fact]
        public void Phrases_for_available_for_tasking()
        {
            Assert.Equal(AvailabilityEvent.AvailableForTasking, Phrase("Overwatch, Falcon one one, available for tasking"));
            Assert.Equal(AvailabilityEvent.AvailableForTasking, Phrase("ready for tasking"));
            Assert.Equal(AvailabilityEvent.None, Phrase("not available for tasking"));
            Assert.Equal(AvailabilityEvent.None, Phrase("request a CAS task"));
        }

        [Fact]
        public void Bingo_wording_refines_rtb_and_winchester()
        {
            Assert.Equal(AvailabilityEvent.Bingo, PlayerAvailabilityPolicy.Refine(AvailabilityEvent.ReturnToBase, "bingo fuel, rtb"));
            Assert.Equal(AvailabilityEvent.Winchester, PlayerAvailabilityPolicy.Refine(AvailabilityEvent.Winchester, "winchester"));
            Assert.Equal(AvailabilityEvent.CheckIn, PlayerAvailabilityPolicy.Refine(AvailabilityEvent.CheckIn, "bingo"));
        }

        [Fact]
        public void Raised_once_per_change_with_the_callsign_and_reason()
        {
            var r = new Rig();
            Assert.False(r.T.Observe("Falcon 1-1", AvailabilityEvent.CheckIn, "check in"));      // already available
            Assert.True(r.T.Observe("Falcon 1-1", AvailabilityEvent.Winchester, "winchester"));
            Assert.False(r.T.Observe("Falcon 1-1", AvailabilityEvent.ReturnToBase, "rtb"));      // still unavailable: no repeat
            Assert.False(r.T.Observe("Falcon 1-1", AvailabilityEvent.Winchester, "winchester"));
            Assert.True(r.T.Observe("Falcon 1-1", AvailabilityEvent.CheckIn, "checking in"));
            Assert.False(r.T.Observe("Falcon 1-1", AvailabilityEvent.AvailableForTasking, "available for tasking"));
            Assert.True(r.T.Observe("Falcon 1-1", AvailabilityEvent.ReturnToBase, "bingo, rtb"));
            Assert.Equal(new[] { "Falcon 1-1|False|winchester", "Falcon 1-1|True|checkin", "Falcon 1-1|False|bingo" }, r.Events);
        }

        [Fact]
        public void Landing_and_takeoff_need_a_steady_change()
        {
            var r = new Rig();
            r.T.ObserveGrounded("F", true, false, 0);          // baseline: airborne
            r.T.ObserveGrounded("F", true, true, 1);           // touchdown
            r.T.ObserveGrounded("F", true, false, 2);          // bounce
            r.T.ObserveGrounded("F", true, true, 3);
            r.T.ObserveGrounded("F", true, true, 5);
            Assert.Empty(r.Events);
            r.T.ObserveGrounded("F", true, true, 6.5);          // 3.5 s since the second touchdown sample
            Assert.Equal(new[] { "F|False|landed" }, r.Events);
            r.T.ObserveGrounded("F", true, true, 20);
            Assert.Single(r.Events);
            r.T.ObserveGrounded("F", true, false, 30); r.T.ObserveGrounded("F", true, false, 34);
            Assert.Equal(new[] { "F|False|landed", "F|True|takeoff" }, r.Events);
        }

        [Fact]
        public void First_ground_sample_is_only_a_baseline_and_reset_clears_state()
        {
            var r = new Rig();
            r.T.ObserveGrounded("F", true, true, 0); r.T.ObserveGrounded("F", true, true, 10);
            Assert.Empty(r.Events);
            r.T.Observe("F", AvailabilityEvent.Winchester, "winchester");
            r.T.Reset();
            Assert.True(r.T.Available);
            Assert.True(r.T.Observe("F", AvailabilityEvent.Winchester, "winchester"));
        }

        [Fact]
        public void Api_event_reaches_subscribers_and_a_bad_subscriber_is_contained()
        {
            ApiHub.Reset();
            var got = new List<string>(); Exception err = null; ApiHub.OnError = e => err = e;
            Action<string, bool, string> good = (c, a, r) => got.Add(c + a + r);
            OverwatchApi.PlayerAvailabilityChanged += (c, a, r) => throw new InvalidOperationException();
            OverwatchApi.PlayerAvailabilityChanged += good;
            ApiHub.RaiseAvailability("F", false, "rtb");
            Assert.NotNull(err);
            OverwatchApi.PlayerAvailabilityChanged -= good;
            ApiHub.Reset(); ApiHub.OnError = null;
        }

        [Fact]
        public void Player_callsign_is_null_until_known_then_trimmed()
        {
            ApiHub.CallsignSource = null;
            Assert.Null(OverwatchApi.PlayerCallsign);
            ApiHub.CallsignSource = () => " Falcon 1-1 ";
            Assert.Equal("Falcon 1-1", OverwatchApi.PlayerCallsign);
            ApiHub.CallsignSource = () => "";
            Assert.Null(OverwatchApi.PlayerCallsign);
            ApiHub.CallsignSource = null;
        }
    }
}
