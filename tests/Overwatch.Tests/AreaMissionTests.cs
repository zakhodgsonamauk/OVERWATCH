using Overwatch.Api;
using Overwatch.Comms;
using Xunit;

namespace Overwatch.Tests
{
    [Collection("api")]
    public class AreaMissionTests
    {
        // Area centred 10 km north of the player, 2 km radius.
        const float Cz = 10000f, R = 2000f;

        [Fact]
        public void Only_tracks_inside_the_area_are_assigned_even_if_others_are_nearer()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            var s = World.Make(1);
            World.Track(s, 10, 0, 3000, Kind.Ground);          // nearer to the player, outside the area
            World.Track(s, 11, 500, Cz + 500, Kind.Ground);    // inside
            h.Tick(s);
            var a = Assert.Single(h.Assigned);
            Assert.Equal(1, a.Mission); Assert.Equal(11u, a.Target);
            Assert.Contains("Bearing", a.Brief); Assert.Single(h.Said);   // briefs with bearing and range as today
        }

        [Fact]
        public void Preferred_target_is_assigned_first_even_when_farther()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R, preferred: 12);
            var s = World.Make(1);
            World.Track(s, 11, 0, Cz - 1500, Kind.Ground);     // closer to the player
            World.Track(s, 12, 0, Cz + 1500, Kind.Ground);     // preferred
            h.Tick(s);
            Assert.Equal(12u, Assert.Single(h.Assigned).Target);
        }

        [Fact]
        public void Preferred_target_undetected_or_outside_is_ignored_until_both_detected_and_inside()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R, preferred: 12);
            var s = World.Make(1);
            World.Track(s, 11, 0, Cz, Kind.Ground);
            World.Track(s, 12, 0, Cz + 500, Kind.Ground, observed: false);   // not detected
            h.Tick(s);
            Assert.Equal(11u, Assert.Single(h.Assigned).Target);

            var h2 = new Harness(); h2.Add(2, OverwatchMissionRole.Cas, 0, Cz, R, preferred: 13);
            var s2 = World.Make(1);
            World.Track(s2, 11, 0, Cz, Kind.Ground);
            World.Track(s2, 13, 0, Cz + 9000, Kind.Ground);                  // detected but outside the area
            h2.Tick(s2);
            Assert.Equal(11u, Assert.Single(h2.Assigned).Target);
        }

        [Fact]
        public void Role_decides_which_tracks_are_eligible()
        {
            // Each world holds a nearer track of the wrong kind and the right one; only the right kind may be assigned.
            Assert.Equal(20u, Pick(OverwatchMissionRole.Cap, (30, Kind.Ground, 0), (20, Kind.Air, 300)));
            Assert.Equal(21u, Pick(OverwatchMissionRole.Sead, (30, Kind.Ground, 0), (21, Kind.AirDefense, 300)));
            Assert.Equal(22u, Pick(OverwatchMissionRole.MaritimeStrike, (30, Kind.Ground, 0), (22, Kind.Ship, 300)));
            Assert.Equal(23u, Pick(OverwatchMissionRole.Cas, (24, Kind.Building, 0), (23, Kind.Ground, 300)));
            Assert.Equal(24u, Pick(OverwatchMissionRole.Strike, (20, Kind.Air, 0), (24, Kind.Building, 300)));
            Assert.Equal(0u, Pick(OverwatchMissionRole.Cas, (24, Kind.Building, 0)));       // nothing eligible: no assignment
        }
        static uint Pick(OverwatchMissionRole role, params (uint Id, Kind Kind, float X)[] tracks)
        {
            var h = new Harness(); h.Add(1, role, 0, Cz, 5000);
            var s = World.Make(1);
            foreach (var t in tracks) World.Track(s, t.Id, t.X, Cz, t.Kind);
            h.Tick(s);
            return h.Assigned.Count == 0 ? 0u : h.Assigned[0].Target;
        }

        [Fact]
        public void Mission_with_no_detected_match_stays_open_and_rechecks_every_ten_seconds()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            h.Tick(World.Make(0));
            Assert.Empty(h.Assigned); Assert.Single(h.Board.Missions);
            var s5 = World.Make(5); World.Track(s5, 11, 0, Cz, Kind.Ground);
            h.Tick(s5);
            Assert.Empty(h.Assigned);                                   // next check not due yet
            var s10 = World.Make(10); World.Track(s10, 11, 0, Cz, Kind.Ground);
            h.Tick(s10);
            Assert.Equal(11u, Assert.Single(h.Assigned).Target);
            Assert.Empty(h.Completed); Assert.Empty(h.Cancelled);
        }

        [Fact]
        public void Reassigns_to_the_next_target_when_the_assigned_one_dies()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            var s1 = World.Make(1); World.Track(s1, 11, 0, Cz - 100, Kind.Ground); World.Track(s1, 12, 0, Cz + 100, Kind.Ground);
            h.Tick(s1);
            uint firstTarget = Assert.Single(h.Assigned).Target;
            uint other = firstTarget == 11 ? 12u : 11u;
            var s2 = World.Make(2); World.Track(s2, 11, 0, Cz - 100, Kind.Ground); World.Track(s2, 12, 0, Cz + 100, Kind.Ground);
            World.Kill(s2, firstTarget);
            h.Tick(s2);
            Assert.Equal(2, h.Assigned.Count);
            Assert.Equal(other, h.Assigned[1].Target);
            Assert.Empty(h.Completed);
        }

        [Fact]
        public void Completion_fires_once_after_all_found_targets_are_destroyed()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            var s1 = World.Make(1); World.Track(s1, 11, 0, Cz, Kind.Ground);
            h.Tick(s1);
            var s2 = World.Make(2); World.Track(s2, 11, 0, Cz, Kind.Ground); World.Kill(s2, 11);
            h.Tick(s2);                                             // first empty check
            Assert.Empty(h.Completed);
            var s12 = World.Make(12); World.Track(s12, 11, 0, Cz, Kind.Ground); World.Kill(s12, 11);
            h.Tick(s12);                                            // second empty check: done
            Assert.Equal(new[] { 1 }, h.Completed);
            Assert.Contains("task complete", h.Said[h.Said.Count - 1]);
            for (int t = 13; t < 60; t += 5) h.Tick(World.Make(t));
            Assert.Single(h.Completed);                             // never again
            Assert.Empty(h.Board.Missions); Assert.Empty(h.Cancelled);
        }

        [Fact]
        public void New_target_appearing_before_the_second_empty_check_keeps_the_mission_going()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            var s1 = World.Make(1); World.Track(s1, 11, 0, Cz, Kind.Ground); h.Tick(s1);
            var s2 = World.Make(2); World.Track(s2, 11, 0, Cz, Kind.Ground); World.Kill(s2, 11); h.Tick(s2);
            var s12 = World.Make(12); World.Track(s12, 11, 0, Cz, Kind.Ground); World.Kill(s12, 11); World.Track(s12, 13, 0, Cz, Kind.Ground);
            h.Tick(s12);
            Assert.Empty(h.Completed);
            Assert.Equal(13u, h.Assigned[1].Target);
        }

        [Fact]
        public void Mission_times_out_and_reports_cancelled_once()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R, timeout: 60);
            h.Tick(World.Make(30));
            Assert.Empty(h.Cancelled);
            h.Tick(World.Make(61)); h.Tick(World.Make(80));
            var c = Assert.Single(h.Cancelled);
            Assert.Equal((1, "timeout"), c);
            Assert.Empty(h.Board.Missions);
        }

        [Fact]
        public void Remove_cancels_once_and_unknown_ids_are_refused()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            Assert.True(h.Board.Remove(1, "removed"));
            Assert.False(h.Board.Remove(1, "removed"));
            Assert.False(h.Board.Remove(99, "removed"));
            Assert.Equal((1, "removed"), Assert.Single(h.Cancelled));
        }

        [Fact]
        public void Board_add_is_capped()
        {
            var h = new Harness();
            for (int i = 1; i <= AreaMissionBoard.MaxMissions + 1; i++) h.Add(i, OverwatchMissionRole.Cas, 0, Cz, R);
            Assert.Equal(AreaMissionBoard.MaxMissions, h.Board.Missions.Count);
            Assert.Equal((AreaMissionBoard.MaxMissions + 1, "board full"), Assert.Single(h.Cancelled));
        }

        [Fact]
        public void Current_mission_exposes_a_map_marker_only_while_a_target_is_assigned()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R);
            Assert.False(h.Board.TryCurrent(out _, out _));
            var s = World.Make(1); World.Track(s, 11, 0, Cz, Kind.Ground); h.Tick(s);
            Assert.True(h.Board.TryCurrent(out var pos, out var label));
            Assert.Equal(Cz, pos.z); Assert.False(string.IsNullOrEmpty(label));
        }

        [Fact]
        public void Marker_is_at_the_centre_with_role_and_issuer_while_searching()
        {
            var h = new Harness(); h.Board.Add(Req(1, "BASTION"), 5f);
            Assert.True(h.Board.TryMarker(false, float.NegativeInfinity, out var pos, out var label));
            Assert.Equal(Cz, pos.z); Assert.Equal("CAS / BASTION - searching", label);
        }

        [Fact]
        public void Marker_follows_the_assigned_track_once_there_is_one()
        {
            var h = new Harness(); h.Board.Add(Req(1, "BASTION"), 0f);
            var s = World.Make(1); World.Track(s, 11, 500, Cz + 500, Kind.Ground); h.Tick(s);
            Assert.True(h.Board.TryMarker(false, float.NegativeInfinity, out var pos, out var label));
            Assert.Equal(Cz + 500, pos.z); Assert.DoesNotContain("searching", label);
        }

        [Fact]
        public void Newest_mission_replaces_the_marker_at_once()
        {
            var h = new Harness(); h.Board.Add(Req(1, "OLD"), 0f);
            h.Board.Remove(1, "removed");
            var r = Req(2, "NEW"); r.Centre = new Overwatch.Game.GPos(100, 0, 20000f); h.Board.Add(r, 10f);
            Assert.True(h.Board.TryMarker(false, float.NegativeInfinity, out var pos, out var label));
            Assert.Equal(20000f, pos.z); Assert.Contains("NEW", label);
            // Old one still open: the newer one still wins.
            var h2 = new Harness(); h2.Board.Add(Req(1, "OLD"), 0f); h2.Board.Add(r, 10f);
            h2.Board.TryMarker(false, float.NegativeInfinity, out pos, out label); Assert.Contains("NEW", label);
        }

        [Fact]
        public void Older_own_task_does_not_hide_a_newer_area_mission_but_a_newer_own_task_wins()
        {
            var h = new Harness(); h.Board.Add(Req(1, "BASTION"), 10f);
            Assert.True(h.Board.TryMarker(true, 5f, out _, out _));     // own task given before the area mission
            Assert.False(h.Board.TryMarker(true, 10f, out _, out _));   // own task given at/after it
            Assert.False(h.Board.TryMarker(true, 20f, out _, out _));
            Assert.False(new Harness().Board.TryMarker(false, 0f, out _, out _));   // no missions
        }

        static MissionRequest Req(int id, string issuer) => new MissionRequest { Id = id, Role = OverwatchMissionRole.Cas,
            Centre = new Overwatch.Game.GPos(0, 0, Cz), Radius = R, Issuer = issuer, TimeoutSeconds = 600 };

        [Fact]
        public void Request_validation_rejects_bad_areas()
        {
            Assert.False(ApiMap.ValidMission(0, new Overwatch.Game.GPos(0, 0, 0)));
            Assert.False(ApiMap.ValidMission(float.NaN, new Overwatch.Game.GPos(0, 0, 0)));
            Assert.False(ApiMap.ValidMission(2000, new Overwatch.Game.GPos(float.NaN, 0, 0)));
            Assert.True(ApiMap.ValidMission(4000, new Overwatch.Game.GPos(1, 2, 3)));
        }

        [Fact]
        public void Add_through_the_public_api_allocates_ids_and_queues_for_the_director()
        {
            ApiHub.Reset(); ApiHub.Available = true;
            int a = OverwatchApi.AddAreaMission(OverwatchMissionRole.Sead, new Overwatch.Game.GPos(0, 0, Cz), 4000, 0, "Sabre", "SAM belt");
            int b = OverwatchApi.AddAreaMission(OverwatchMissionRole.Cas, new Overwatch.Game.GPos(0, 0, Cz), 0, 0, "Sabre", "bad radius");
            Assert.True(a > 0); Assert.Equal(0, b);
            Assert.True(ApiHub.TryDequeueMission(out var r));
            Assert.Equal(a, r.Id); Assert.Equal(OverwatchMissionRole.Sead, r.Role); Assert.Equal("Sabre", r.Issuer);
            Assert.True(OverwatchApi.RemoveMission(a));
            Assert.True(ApiHub.TryDequeueMission(out var rm)); Assert.True(rm.Remove); Assert.Equal(a, rm.Id);
            Assert.False(OverwatchApi.RemoveMission(9999));
        }
    }
}
