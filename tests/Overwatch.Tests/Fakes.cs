using System.Collections.Generic;
using Overwatch.Api;
using Overwatch.Comms;
using Overwatch.Game;

namespace Overwatch.Tests
{
    internal sealed class FakeSink : ISpeakSink
    {
        internal sealed class Line { public OverwatchStation Station; public OverwatchNet Net; public string Text, Speaker; public int Priority; public bool Urgent; public float Display; }
        internal readonly List<Line> Lines = new List<Line>();
        internal bool Accept = true;
        public bool Speak(OverwatchStation station, OverwatchNet net, string text, int directorPriority, bool urgent, float displaySeconds, string speaker)
        {
            Lines.Add(new Line { Station = station, Net = net, Text = text, Priority = directorPriority, Urgent = urgent, Display = displaySeconds, Speaker = speaker });
            return Accept;
        }
    }

    internal enum Kind { Ground, Building, Ship, Air, AirDefense }

    /// <summary>Builds fake world snapshots: the player at the origin and detected enemy tracks.</summary>
    internal static class World
    {
        internal static Snapshot Make(float time)
        {
            var s = new Snapshot { Time = time, InMission = true };
            s.Player = new PlayerState { Valid = true, Position = new GPos(0, 0, 0) };
            return s;
        }
        internal static void Track(Snapshot s, uint id, float x, float z, Kind kind, bool observed = true, bool friendly = false)
        {
            var pos = new GPos(x, 0, z);
            s.Contacts.Add(new ContactInfo { Id = id, Position = pos, Observed = observed, IsAircraft = kind == Kind.Air, IsAirDefense = kind == Kind.AirDefense, DisplayName = "target " + id });
            s.UnitLifecycles.Add(new UnitLifecycleInfo { Id = id, Position = pos, IsFriendly = friendly,
                IsAircraft = kind == Kind.Air, IsShip = kind == Kind.Ship, IsBuilding = kind == Kind.Building,
                IsGroundVehicle = kind == Kind.Ground || kind == Kind.AirDefense });
        }
        internal static void Kill(Snapshot s, uint id)
        {
            for (int i = 0; i < s.UnitLifecycles.Count; i++)
                if (s.UnitLifecycles[i].Id == id) { var u = s.UnitLifecycles[i]; u.Disabled = true; s.UnitLifecycles[i] = u; }
        }
    }

    /// <summary>A board with its events and speech captured.</summary>
    internal sealed class Harness
    {
        internal readonly AreaMissionBoard Board = new AreaMissionBoard();
        internal readonly List<(int Mission, uint Target, string Brief)> Assigned = new List<(int, uint, string)>();
        internal readonly List<int> Completed = new List<int>();
        internal readonly List<(int Mission, string Why)> Cancelled = new List<(int, string)>();
        internal readonly List<string> Said = new List<string>();
        internal Harness()
        {
            Board.OnAssigned = (m, t, b) => Assigned.Add((m, t, b));
            Board.OnCompleted = m => Completed.Add(m);
            Board.OnCancelled = (m, w) => Cancelled.Add((m, w));
            Board.Say = Said.Add;
        }
        internal void Add(int id, OverwatchMissionRole role, float cx, float cz, float radius, uint preferred = 0, float timeout = 1200f, float now = 0f)
        {
            Board.Add(new MissionRequest { Id = id, Role = role, Centre = new GPos(cx, 0, cz), Radius = radius, Preferred = preferred,
                Issuer = "Marshal", Reason = "test", TimeoutSeconds = timeout }, now);
        }
        internal void Tick(Snapshot s) { Board.Tick(s, "Falcon one-one", "Overwatch"); }
    }
}
