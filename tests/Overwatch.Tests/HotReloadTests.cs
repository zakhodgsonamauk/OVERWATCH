using System.Linq;
using Overwatch.Api;
using Overwatch.Comms;
using Xunit;

namespace Overwatch.Tests
{
    [Collection("api")]
    public class HotReloadTests
    {
        const float Cz = 10000f, R = 2000f;

        [Fact]
        public void State_round_trips_through_json()
        {
            var s = new HotState { MissionInstanceId = 7, SavedAt = 812.5f, FlightRole = 2, CheckedIn = true, TaskGivenAt = float.NegativeInfinity };
            s.Task = new HotState.Coord { Active = true, TargetId = 4000000001, KeyId = 5, X = 1.5f, Y = -2f, Z = 9999.25f, Label = "CAS \"north\"\nline2 é", Role = 2, SeenAt = 800f };
            s.Task.TargetIds.AddRange(new uint[] { 5, 6, 4000000001 });
            var m = new HotState.Mission { Id = 3, Role = 5, Cx = 1, Cy = 2, Cz = 3, Radius = 2000, Preferred = 12, Issuer = "Sabre", Reason = null, AddedAt = 10, ExpiresAt = 1210, NextCheck = 20, EverAssigned = true, EmptyChecks = 1 };
            m.Coord.Active = true; m.Coord.TargetIds.Add(12);
            s.Areas.Add(m);
            s.Texts.Add(new HotState.TextCall { Text = "Falcon one-one, Overwatch. Picture clean.", At = 790f });
            s.Types.Add(new HotState.TypeCall { Type = 4, At = 790f });
            s.Stations.Add(new HotState.StationCall { Station = 2, Text = "Cleared", Controller = "Overwatch", At = 800f });

            var back = HotState.FromJson(s.ToJson());

            Assert.NotNull(back);
            Assert.Equal(s.ToJson(), back.ToJson());
            Assert.Equal(7, back.MissionInstanceId); Assert.True(back.CheckedIn); Assert.Equal(float.NegativeInfinity, back.TaskGivenAt);
            Assert.Equal("CAS \"north\"\nline2 é", back.Task.Label); Assert.Equal(4000000001u, back.Task.TargetId);
            Assert.Equal(new uint[] { 5, 6, 4000000001 }, back.Task.TargetIds.ToArray());
            Assert.Null(back.Areas[0].Reason); Assert.Equal(12u, back.Areas[0].Preferred); Assert.True(back.Areas[0].EverAssigned);
            Assert.Equal("Cleared", back.Stations[0].Text);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"v\":99}")]
        [InlineData("{\"v\":1,\"areas\":[1]}")]
        public void Damaged_or_foreign_state_gives_a_clean_start(string text) => Assert.Null(HotState.FromJson(text));

        [Fact]
        public void Area_missions_survive_a_reload_without_speaking_again()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R, preferred: 12); h.Add(2, OverwatchMissionRole.Cap, 0, 0, 90000);
            var s = World.Make(100);
            World.Track(s, 12, 0, Cz + 500, Kind.Ground); World.Track(s, 40, 0, 20000, Kind.Air);
            h.Tick(s);
            Assert.Equal(2, h.Assigned.Count);

            var saved = new HotState { Areas = h.Board.Capture() };
            var h2 = new Harness();
            h2.Board.Restore(HotState.FromJson(saved.ToJson()).Areas);
            var later = World.Make(130);
            World.Track(later, 12, 0, Cz + 500, Kind.Ground); World.Track(later, 40, 0, 20000, Kind.Air);
            h2.Tick(later);

            Assert.Equal(2, h2.Board.Missions.Count);
            Assert.Empty(h2.Assigned); Assert.Empty(h2.Said); Assert.Empty(h2.Cancelled); // no repeat brief, no API event
            Assert.True(h2.Board.TryCurrent(out _, out var label)); Assert.NotNull(label);
            Assert.Equal(12u, h2.Board.Missions.First(m => m.Id == 1).Coord.TargetId);
        }

        [Fact]
        public void Restored_mission_still_completes_and_still_times_out()
        {
            var h = new Harness(); h.Add(1, OverwatchMissionRole.Cas, 0, Cz, R, timeout: 500);
            var s = World.Make(100); World.Track(s, 11, 0, Cz, Kind.Ground);
            h.Tick(s);
            var h2 = new Harness(); h2.Board.Restore(HotState.FromJson(new HotState { Areas = h.Board.Capture() }.ToJson()).Areas);

            foreach (var t in new[] { 220f, 300f, 380f, 460f }) h2.Tick(World.Make(t));  // target gone: coordinator clears, then empty checks
            Assert.Contains(1, h2.Completed);

            var h3 = new Harness(); h3.Board.Restore(HotState.FromJson(new HotState { Areas = h.Board.Capture() }.ToJson()).Areas);
            h3.Tick(World.Make(700));                                                      // past ExpiresAt (100 + 500 - added at 0 => 500)
            Assert.Contains((1, "timeout"), h3.Cancelled);
        }

        [Fact]
        public void Mission_task_round_trips_with_target_group_and_position()
        {
            var a = new MissionTaskCoordinator();
            var s = World.Make(50); World.Track(s, 11, 100, 3000, Kind.Ground);
            Assert.True(a.TryAssign(s, FlightMissionRole.Cas, "Falcon", "Overwatch", out _));
            var b = new MissionTaskCoordinator();
            b.Restore(HotState.FromJson(new HotState { Task = a.Capture() }.ToJson()).Task);
            Assert.True(b.Active); Assert.Equal(a.TargetId, b.TargetId); Assert.Equal(a.Label, b.Label);
            Assert.Equal(a.Position.z, b.Position.z); Assert.Equal(FlightMissionRole.Cas, b.Role);
            Assert.Null(b.Update(World.Make(55).With(s))); // still tracked: no "stale"/"destroyed" message right after restore
        }

        [Fact]
        public void Recent_calls_and_station_history_come_back_so_calls_are_not_repeated()
        {
            var q = new TransmissionQueue(30f);
            q.MarkQueued("Ancient call.", RadioEventType.RequestedPicture, 10f);
            q.MarkQueued("Picture clean.", RadioEventType.RequestedPicture, 790f);
            var st = new StationTransmissionHistory(); st.Record(VoiceStation.Awacs, "Cleared hot", 795f, "Overwatch");
            var s = new HotState();
            q.ExportHistory(800f, HotState.RecentCallSeconds, s); st.Export(s);

            var q2 = new TransmissionQueue(30f); var st2 = new StationTransmissionHistory();
            var back = HotState.FromJson(s.ToJson()); q2.ImportHistory(back); st2.Import(back);

            Assert.True(q2.IsDuplicate("Picture clean.", 801f, 30f));
            Assert.False(q2.IsDuplicate("Ancient call.", 801f, 30f));          // older than the keep window: dropped
            Assert.True(q2.IsOnCooldown(RadioEventType.RequestedPicture, 801f, 30f));
            Assert.True(st2.TryGet(VoiceStation.Awacs, out var text)); Assert.Equal("Cleared hot", text);
            Assert.True(st2.CanResolveFollowup(VoiceStation.Awacs, "overwatch", 796f, 800f));
        }
    }

    static class SnapshotExt
    {
        // Copies the contacts and unit lifecycles of another world into this one (same time base not needed for the test).
        internal static Overwatch.Game.Snapshot With(this Overwatch.Game.Snapshot into, Overwatch.Game.Snapshot from)
        { into.Contacts.AddRange(from.Contacts); into.UnitLifecycles.AddRange(from.UnitLifecycles); return into; }
    }
}
