using System;
using System.Collections.Generic;
using Overwatch.Api;
using Overwatch.Game;

namespace Overwatch.Comms
{
    /// <summary>Area missions handed in through the public plug-in point. Each mission picks one detected track at a time
    /// inside its circle with the normal MissionTaskCoordinator selection, re-assigns as tracks die, and completes when
    /// none are left. Pure state machine over a Snapshot; speech and events go out through delegates.</summary>
    internal sealed class AreaMissionBoard
    {
        internal sealed class Mission
        {
            internal int Id; internal FlightMissionRole Role; internal GPos Centre; internal float Radius;
            internal uint Preferred; internal string Issuer, Reason;
            internal float AddedAt, ExpiresAt, NextCheck; internal bool EverAssigned; internal int EmptyChecks;
            internal readonly MissionTaskCoordinator Coord = new MissionTaskCoordinator();
            internal bool Has(GPos p) => GPos.Distance2D(p, Centre) <= Radius;
        }
        internal const int MaxMissions = 8;
        internal const float RecheckSeconds = AreaMissionDefaults.RecheckSeconds;
        internal const int EmptyChecksToComplete = 2;
        readonly List<Mission> _missions = new List<Mission>();
        internal IReadOnlyList<Mission> Missions => _missions;
        /// <summary>Spoken by AWACS: brief of a new assignment, or "task complete".</summary>
        internal Action<string> Say;
        internal Action<int, uint, string> OnAssigned = ApiHub.RaiseTarget;
        internal Action<int> OnCompleted = ApiHub.RaiseCompleted;
        internal Action<int, string> OnCancelled = ApiHub.RaiseCancelled;

        internal static FlightMissionRole Map(OverwatchMissionRole role)
        {
            switch (role)
            {
                case OverwatchMissionRole.Cas: return FlightMissionRole.Cas;
                case OverwatchMissionRole.Sead: return FlightMissionRole.Sead;
                case OverwatchMissionRole.Cap: return FlightMissionRole.Cap;
                case OverwatchMissionRole.MaritimeStrike: return FlightMissionRole.MaritimeStrike;
                default: return FlightMissionRole.Strike;
            }
        }

        internal bool Add(MissionRequest r, float now)
        {
            if (_missions.Count >= MaxMissions) { OnCancelled(r.Id, "board full"); return false; }
            _missions.Add(new Mission { Id = r.Id, Role = Map(r.Role), Centre = r.Centre, Radius = r.Radius, Preferred = r.Preferred,
                Issuer = r.Issuer, Reason = r.Reason, AddedAt = now, ExpiresAt = now + r.TimeoutSeconds, NextCheck = now });
            return true;
        }

        internal bool Remove(int id, string reason)
        {
            for (int i = 0; i < _missions.Count; i++)
                if (_missions[i].Id == id) { _missions[i].Coord.Clear(); _missions.RemoveAt(i); OnCancelled(id, reason); return true; }
            return false;
        }

        internal void Tick(Snapshot s, string pilot, string station)
        {
            for (int i = _missions.Count - 1; i >= 0; i--)
            {
                var m = _missions[i];
                if (s.Time >= m.ExpiresAt) { Remove(m.Id, "timeout"); continue; }
                if (m.Coord.Active) { m.Coord.Update(s); if (m.Coord.Active) continue; m.NextCheck = s.Time; }
                if (s.Time < m.NextCheck) continue;
                if (TryAssign(s, m, pilot, station, out string brief))
                {
                    m.EverAssigned = true; m.EmptyChecks = 0;
                    OnAssigned(m.Id, m.Coord.TargetId, brief);
                    if (Say != null) Say(brief);
                    continue;
                }
                m.NextCheck = s.Time + RecheckSeconds;
                // A mission with no match yet stays open; once targets were found, two empty checks in a row end it.
                if (m.EverAssigned && ++m.EmptyChecks >= EmptyChecksToComplete)
                {
                    _missions.RemoveAt(i);
                    OnCompleted(m.Id);
                    if (Say != null) Say(pilot + ", " + station + ". " + MissionTaskCoordinator.Name(m.Role) + " task complete.");
                }
            }
        }

        static bool TryAssign(Snapshot s, Mission m, string pilot, string station, out string brief)
        {
            Func<GPos, bool> area = m.Has;
            brief = null;
            if (m.Preferred != 0 && m.Coord.TryAssign(s, m.Role, pilot, station, out brief, m.Preferred, null, area)) return true;
            return m.Coord.TryAssign(s, m.Role, pilot, station, out brief, 0, null, area);
        }

        /// <summary>First mission with a live assignment, for the map marker.</summary>
        internal bool TryCurrent(out GPos position, out string label)
        {
            foreach (var m in _missions) if (m.Coord.Active) { position = m.Coord.Position; label = m.Coord.Label; return true; }
            position = default(GPos); label = null; return false;
        }

        /// <summary>Marker label of a mission nobody is assigned to yet, e.g. "CAS / BASTION - searching".</summary>
        internal static string SearchingLabel(Mission m) =>
            MissionTaskCoordinator.Name(m.Role).ToUpperInvariant() + (string.IsNullOrEmpty(m.Issuer) ? "" : " / " + m.Issuer) + " - searching";

        /// <summary>HUD/map marker for the area missions. The NEWEST mission decides (a retask replaces the marker at once): its
        /// assigned track when it has one, else its centre labelled "searching". Returns false when there is no mission, or when
        /// OVERWATCH's own mission task (ownActive) was given at or after that mission was added - the newest task given wins.</summary>
        internal bool TryMarker(bool ownActive, float ownGivenAt, out GPos position, out string label)
        {
            Mission newest = null;
            foreach (var m in _missions) if (newest == null || m.AddedAt >= newest.AddedAt) newest = m;
            position = default(GPos); label = null;
            if (newest == null || (ownActive && ownGivenAt >= newest.AddedAt)) return false;
            if (newest.Coord.Active) { position = newest.Coord.Position; label = newest.Coord.Label; }
            else { position = newest.Centre; label = SearchingLabel(newest); }
            return true;
        }

        internal List<HotState.Mission> Capture()
        {
            var list = new List<HotState.Mission>();
            foreach (var m in _missions)
                list.Add(new HotState.Mission { Id = m.Id, Role = (int)m.Role, Cx = m.Centre.x, Cy = m.Centre.y, Cz = m.Centre.z, Radius = m.Radius, Preferred = m.Preferred,
                    Issuer = m.Issuer, Reason = m.Reason, AddedAt = m.AddedAt, ExpiresAt = m.ExpiresAt, NextCheck = m.NextCheck, EverAssigned = m.EverAssigned,
                    EmptyChecks = m.EmptyChecks, Coord = m.Coord.Capture() });
            return list;
        }

        /// <summary>Hot reload: replaces the board with saved missions. Silent: no speech, no API events (the plug-in already knows them).</summary>
        internal void Restore(IEnumerable<HotState.Mission> saved)
        {
            _missions.Clear();
            foreach (var s in saved)
            {
                if (_missions.Count >= MaxMissions) break;
                var m = new Mission { Id = s.Id, Role = (FlightMissionRole)s.Role, Centre = new GPos(s.Cx, s.Cy, s.Cz), Radius = s.Radius, Preferred = s.Preferred,
                    Issuer = s.Issuer, Reason = s.Reason, AddedAt = s.AddedAt, ExpiresAt = s.ExpiresAt, NextCheck = s.NextCheck, EverAssigned = s.EverAssigned, EmptyChecks = s.EmptyChecks };
                m.Coord.Restore(s.Coord);
                _missions.Add(m);
            }
        }

        internal void CancelAll(string reason) { while (_missions.Count > 0) Remove(_missions[0].Id, reason); }
    }
}
