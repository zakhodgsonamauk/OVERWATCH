using System;
using System.Collections.Generic;
using System.Linq;
using Overwatch.Api;
using Overwatch.Comms;
using Overwatch.Game;
using Xunit;
using Xunit.Abstractions;

namespace Overwatch.Tests
{
    public class PictureTests
    {
        readonly ITestOutputHelper _out;
        public PictureTests(ITestOutputHelper output) { _out = output; }

        static Snapshot Scene()
        {
            var s = World.Make(100f);
            s.Player = new PlayerState { Valid = true, AircraftName = "FS-20B Vortex", Position = new GPos(0, 5000, 0), AltitudeMslM = 5000,
                SpeedMs = 200f, HeadingDeg = 90f, FuelFraction = 0.62f, Grounded = false, Weapons = "2x AAM-36, 4x AGM-48, gun 400" };
            World.Track(s, 10, 30000, 0, Kind.Air);
            World.Track(s, 11, 4000, 0, Kind.Ground);
            World.Track(s, 12, 9000, 0, Kind.AirDefense);
            World.Track(s, 13, 15000, 0, Kind.Ship);
            World.Track(s, 14, 2000, 0, Kind.Building);
            World.Track(s, 15, 500, 0, Kind.Ground, observed: false);   // stale track: not currently detected
            // A unit that exists in the world but the side has not detected: in lifecycles only.
            s.UnitLifecycles.Add(new UnitLifecycleInfo { Id = 99, Position = new GPos(100, 0, 0), IsAircraft = true });
            return s;
        }

        [Fact] public void Only_detected_tracks_appear()
        {
            var p = PictureBuilder.Build(Scene(), 50, "Falcon 1-1");
            Assert.DoesNotContain(p.Contacts, c => c.TrackId == 99);
            Assert.DoesNotContain(p.Contacts, c => c.TrackId == 15);
            Assert.Equal(5, p.Contacts.Count);
        }
        [Fact] public void Missiles_are_left_out_like_the_own_picture()
        {
            var s = Scene(); s.Contacts.Add(new ContactInfo { Id = 77, Position = new GPos(10, 0, 0), Observed = true, IsMissile = true });
            Assert.DoesNotContain(PictureBuilder.Build(s, 50, "x").Contacts, c => c.TrackId == 77);
        }
        [Fact] public void Contacts_are_nearest_first()
        {
            var p = PictureBuilder.Build(Scene(), 50, "Falcon 1-1");
            Assert.Equal(new uint[] { 14, 11, 12, 13, 10 }, p.Contacts.Select(c => c.TrackId).ToArray());
        }
        [Fact] public void The_limit_keeps_the_nearest()
        {
            var p = PictureBuilder.Build(Scene(), 2, "Falcon 1-1");
            Assert.Equal(new uint[] { 14, 11 }, p.Contacts.Select(c => c.TrackId).ToArray());
            Assert.Empty(PictureBuilder.Build(Scene(), 0, "x").Contacts);
            Assert.Empty(PictureBuilder.Build(Scene(), -3, "x").Contacts);
        }
        [Fact] public void Kinds_are_mapped()
        {
            var p = PictureBuilder.Build(Scene(), 50, "x");
            string K(uint id) => p.Contacts.First(c => c.TrackId == id).Kind;
            Assert.Equal("air", K(10)); Assert.Equal("ground", K(11)); Assert.Equal("sam", K(12)); Assert.Equal("sea", K(13)); Assert.Equal("structure", K(14));
            Assert.All(p.Contacts, c => Assert.Equal("hostile", c.Side));
        }
        [Fact] public void Player_state_comes_from_the_player_snapshot()
        {
            var p = PictureBuilder.Build(Scene(), 1, "Falcon 1-1");
            Assert.Equal("Falcon 1-1", p.Callsign); Assert.Equal("FS-20B Vortex", p.AircraftType);
            Assert.Equal("2x AAM-36, 4x AGM-48, gun 400", p.Weapons);
            Assert.Equal(62f, p.FuelPercent, 1); Assert.True(p.Airborne);
            Assert.Equal(5000f, p.AltitudeMeters); Assert.Equal(388.8f, p.SpeedKnots, 1); Assert.Equal(90f, p.HeadingDegrees);
        }
        [Fact] public void On_the_ground_is_not_airborne()
        {
            var s = Scene(); var pl = s.Player; pl.Grounded = true; s.Player = pl;
            Assert.False(PictureBuilder.Build(s, 1, "x").Airborne);
        }
        [Fact] public void Seconds_since_seen_counts_from_the_last_sighting()
        {
            var s = Scene(); var c = s.Contacts.First(x => x.Id == 11); s.Contacts.Remove(c); c.LastSpottedTime = 70f; s.Contacts.Add(c);
            Assert.Equal(30f, PictureBuilder.Build(s, 50, "x").Contacts.First(x => x.TrackId == 11).SecondsSinceSeen);
        }
        [Fact] public void No_mission_or_no_aircraft_gives_null()
        {
            Assert.Null(PictureBuilder.Build(null, 5, "x"));
            var s = Scene(); s.InMission = false; Assert.Null(PictureBuilder.Build(s, 5, "x"));
            s = Scene(); s.Player = default; Assert.Null(PictureBuilder.Build(s, 5, "x"));
        }
        [Fact] public void Sample_picture_rendered_as_text()
        {
            string text = PictureBuilder.Render(PictureBuilder.Build(Scene(), 3, "Falcon 1-1"));
            _out.WriteLine(text);
            Assert.StartsWith("PLAYER: Falcon 1-1 FS-20B Vortex alt 5000m 389kt hdg 90 fuel 62% airborne; weapons: 2x AAM-36, 4x AGM-48, gun 400", text);
            Assert.Contains("CONTACTS:", text);
        }

        [Fact] public void Weapon_summary_groups_names_and_puts_guns_last()
        {
            var e = new[] { new WeaponSummary.Entry { Name = "M61", Count = 400, Gun = true }, new WeaponSummary.Entry { Name = "AAM-36", Count = 1 },
                new WeaponSummary.Entry { Name = "AGM-48", Count = 4 }, new WeaponSummary.Entry { Name = "AAM-36", Count = 1 }, new WeaponSummary.Entry { Name = "Empty", Count = 0 } };
            Assert.Equal("2x AAM-36, 4x AGM-48, gun 400", WeaponSummary.Build(e));
            Assert.Equal("", WeaponSummary.Build(null));
        }
    }

    [Collection("api")]
    public class PictureApiTests
    {
        public PictureApiTests() { ApiHub.Reset(); ApiHub.Available = false; ApiHub.PictureSource = null; ApiHub.CallsignSource = null; ApiHub.OnError = null; }

        [Fact] public void Null_before_a_mission()
        {
            Assert.Null(OverwatchApi.GetPicture(5));                 // not available
            ApiHub.Available = true;
            Assert.Null(OverwatchApi.GetPicture(5));                 // no source yet
            ApiHub.PictureSource = () => null;
            Assert.Null(OverwatchApi.GetPicture(5));                 // no snapshot
            ApiHub.PictureSource = () => new Snapshot { InMission = false };
            Assert.Null(OverwatchApi.GetPicture(5));
        }
        [Fact] public void Returns_the_picture_in_a_mission()
        {
            ApiHub.Available = true; var s = World.Make(1f); World.Track(s, 5, 100, 0, Kind.Ground);
            ApiHub.PictureSource = () => s; ApiHub.CallsignSource = () => " Falcon 1-1 ";
            var p = OverwatchApi.GetPicture(5);
            Assert.Equal("Falcon 1-1", p.Callsign); Assert.Single(p.Contacts);
        }
        [Fact] public void An_error_logs_once_and_returns_null()
        {
            ApiHub.Available = true; int logged = 0; ApiHub.OnError = e => logged++;
            ApiHub.PictureSource = () => throw new InvalidOperationException("boom");
            Assert.Null(OverwatchApi.GetPicture(5)); Assert.Null(OverwatchApi.GetPicture(5)); Assert.Null(OverwatchApi.GetPicture(5));
            Assert.Equal(1, logged);
        }
    }

    [Collection("api")]
    public class InterpretTests
    {
        int _heard, _unmatched, _handled; OverwatchTranscript _last;
        public InterpretTests()
        {
            ApiHub.Reset(); ApiHub.Available = true; ApiHub.OnError = null;
            OverwatchApi.TranscriptHeard += t => { _heard++; return false; };
            OverwatchApi.TranscriptUnmatched += t => { _unmatched++; return false; };
        }
        /// <summary>What the director does for one transcript: the Heard check, then (unmatched) the Unmatched check.</summary>
        void Director(OverwatchTranscript t, bool matched)
        {
            _handled++; _last = t;
            if (ApiHub.Hear(t)) return;
            if (!matched) ApiHub.Unmatch(t);
        }
        void Drain(bool matched)
        {
            while (ApiHub.TryDequeueInterpret(out var t)) ApiHub.RunInterpret(t, x => Director(x, matched));
        }

        [Fact] public void A_normal_transcript_raises_heard()
        {
            Director(new OverwatchTranscript { Text = "picture" }, true);
            Assert.Equal(1, _heard);
        }
        [Fact] public void Interpret_goes_through_the_handler_without_raising_heard()
        {
            Assert.True(OverwatchApi.Interpret(new OverwatchTranscript { Text = "Overwatch, picture", Net = OverwatchNet.Command, Station = OverwatchStation.Awacs }));
            Drain(matched: true);
            Assert.Equal(1, _handled); Assert.Equal(0, _heard); Assert.Equal(0, _unmatched);
            Assert.Equal("Overwatch, picture", _last.Text);
        }
        [Fact] public void Interpret_still_raises_unmatched()
        {
            OverwatchApi.Interpret(new OverwatchTranscript { Text = "mumble", Net = OverwatchNet.Command });
            Drain(matched: false);
            Assert.Equal(0, _heard); Assert.Equal(1, _unmatched);
        }
        [Fact] public void Heard_works_again_after_an_interpret()
        {
            OverwatchApi.Interpret(new OverwatchTranscript { Text = "a" }); Drain(true);
            Director(new OverwatchTranscript { Text = "b" }, true);
            Assert.Equal(1, _heard);
        }
        [Fact] public void A_handler_failure_clears_the_flag()
        {
            ApiHub.RunInterpret(new OverwatchTranscript { Text = "x" }, t => throw new Exception("bad"));
            Assert.False(ApiHub.Interpreting);
        }
        [Fact] public void Interpret_refuses_when_it_cannot_queue()
        {
            Assert.False(OverwatchApi.Interpret(null));
            Assert.False(OverwatchApi.Interpret(new OverwatchTranscript { Text = "  " }));
            ApiHub.Available = false;
            Assert.False(OverwatchApi.Interpret(new OverwatchTranscript { Text = "picture" }));
            ApiHub.Available = true;
            for (int i = 0; i < ApiHub.MaxQueued; i++) Assert.True(OverwatchApi.Interpret(new OverwatchTranscript { Text = "a" }));
            Assert.False(OverwatchApi.Interpret(new OverwatchTranscript { Text = "a" }));
        }
        [Theory]
        [InlineData(OverwatchNet.Command, OverwatchStation.Awacs, (int)RadioNet.Command)]
        [InlineData(OverwatchNet.Command, OverwatchStation.Tower, (int)RadioNet.Tower)]
        [InlineData(OverwatchNet.Tower, OverwatchStation.Command, (int)RadioNet.Tower)]
        [InlineData(OverwatchNet.Tactical, OverwatchStation.Ground, (int)RadioNet.Tactical)]
        [InlineData(OverwatchNet.Tactical, OverwatchStation.Command, (int)RadioNet.Tactical)]
        [InlineData(OverwatchNet.Hq, OverwatchStation.Command, (int)RadioNet.Command)]
        [InlineData(OverwatchNet.Air, OverwatchStation.Awacs, (int)RadioNet.Command)]
        public void Net_and_station_decide_the_net(OverwatchNet net, OverwatchStation station, int expected)
        { Assert.Equal((RadioNet)expected, ApiMap.InterpretNet(net, station)); }
    }

    [Collection("api")]
    public class TuningTests
    {
        sealed class Panel : ITuningTarget
        {
            public bool Transmitting { get; set; }
            public RadioNet Selected = RadioNet.Command;
            public readonly Dictionary<RadioNet, bool> Monitors = new Dictionary<RadioNet, bool>();
            public readonly Dictionary<RadioNet, bool> SavedConfig = new Dictionary<RadioNet, bool>();
            public readonly List<string> Log = new List<string>();
            public void SetMonitor(RadioNet net, bool on) { Monitors[net] = on; SavedConfig[net] = on; Log.Add("monitor " + net + "=" + on); }
            public void Select(RadioNet net) { Selected = net; Log.Add("select " + net); }
        }
        readonly Panel _panel = new Panel();
        public TuningTests() { ApiHub.Reset(); ApiHub.Available = true; ApiHub.Tuning = _panel; }

        [Theory]
        [InlineData(OverwatchNet.Command, (int)RadioNet.Command)] [InlineData(OverwatchNet.Tactical, (int)RadioNet.Tactical)] [InlineData(OverwatchNet.Air, (int)RadioNet.Air)]
        [InlineData(OverwatchNet.Tower, (int)RadioNet.Tower)] [InlineData(OverwatchNet.Hq, (int)RadioNet.Hq)]
        public void SetMonitor_changes_state_and_config_for_every_net(OverwatchNet net, int mappedId)
        {
            var mapped = (RadioNet)mappedId;
            OverwatchApi.SetMonitor(net, false); Assert.False(_panel.Monitors[mapped]); Assert.False(_panel.SavedConfig[mapped]);
            OverwatchApi.SetMonitor(net, true); Assert.True(_panel.Monitors[mapped]); Assert.True(_panel.SavedConfig[mapped]);
            Assert.Equal(2, _panel.Log.Count);
        }
        [Theory]
        [InlineData(OverwatchNet.Tactical, (int)RadioNet.Tactical)] [InlineData(OverwatchNet.Hq, (int)RadioNet.Hq)] [InlineData(OverwatchNet.Tower, (int)RadioNet.Tower)]
        public void SelectNet_changes_the_selected_net(OverwatchNet net, int mapped)
        { OverwatchApi.SelectNet(net); Assert.Equal((RadioNet)mapped, _panel.Selected); }
        [Fact] public void SelectNet_is_ignored_while_transmitting()
        { _panel.Transmitting = true; OverwatchApi.SelectNet(OverwatchNet.Hq); Assert.Equal(RadioNet.Command, _panel.Selected); }
        [Fact] public void SetMonitor_still_works_while_transmitting()
        { _panel.Transmitting = true; OverwatchApi.SetMonitor(OverwatchNet.Hq, false); Assert.False(_panel.Monitors[RadioNet.Hq]); }
        [Fact] public void An_unknown_net_changes_nothing()
        {
            OverwatchApi.SetMonitor((OverwatchNet)42, true); OverwatchApi.SelectNet((OverwatchNet)42);
            Assert.Empty(_panel.Log);
        }
        [Fact] public void Without_a_running_panel_nothing_happens_and_nothing_throws()
        { ApiHub.Tuning = null; OverwatchApi.SetMonitor(OverwatchNet.Hq, true); OverwatchApi.SelectNet(OverwatchNet.Hq); }
    }
}
