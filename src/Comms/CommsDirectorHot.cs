using System;
using Overwatch.Game;

namespace Overwatch.Comms
{
    /// <summary>Hot reload hand-over (see docs hot-reload-contract). Kept: area missions and their assignments, the player's
    /// mission task and when it was given, the flight role, the "checked in" flag and recent radio calls (so the new copy does
    /// not repeat them). Lost: everything else (queued but unspoken lines, ground-support and naval task state, readbacks,
    /// conversations, easter-egg roll, map/HUD objects: these rebuild from the live game within a few polls).</summary>
    internal sealed partial class CommsDirector
    {
        private HotState _pendingHot;
        private int _hotMissionInstance = int.MinValue;

        internal string HotSave()
        {
            var s = new HotState
            {
                MissionInstanceId = _apiMissionInstance == int.MinValue ? 0 : _apiMissionInstance, SavedAt = _pilotNow,
                Areas = _areaMissions.Capture(), Task = _missionTask.Capture(), TaskGivenAt = _missionTaskGivenAt,
                FlightRole = (int)_flightMissionRole, CheckedIn = _checkedInThisSortie
            };
            if (_apiMissionInstance == int.MinValue) return null; // never saw a mission: nothing to hand over
            _queue.ExportHistory(_pilotNow, HotState.RecentCallSeconds, s);
            _stationTransmissionHistory.Export(s);
            return s.ToJson();
        }

        internal void HotLoad(string json)
        {
            _pendingHot = HotState.FromJson(json);
            if (_pendingHot == null && !string.IsNullOrEmpty(json)) _log?.LogWarning("[overwatch] hot state unreadable; starting clean");
        }

        private void ApplyPendingHotState(Snapshot snapshot)
        {
            var s = _pendingHot;
            if (s == null) return;
            _pendingHot = null;
            if (s.MissionInstanceId != snapshot.MissionInstanceId)
            {
                _log?.LogInfo("[overwatch] hot state dropped: mission changed");
                return;
            }
            _apiMissionInstance = snapshot.MissionInstanceId; // same mission: DrainApi must not cancel the restored area missions
            _areaMissions.Restore(s.Areas);
            _missionTask.Restore(s.Task);
            _missionTaskGivenAt = s.TaskGivenAt;
            _flightMissionRole = (FlightMissionRole)s.FlightRole;
            if (s.CheckedIn) { _checkedInThisSortie = true; _awaitingAwacsCheckIn = false; _checkInReminderDue = float.PositiveInfinity; }
            _queue.ImportHistory(s);
            _stationTransmissionHistory.Import(s);
            _log?.LogInfo("[overwatch] hot state restored: " + s.Areas.Count + " area missions, task " + (s.Task.Active ? "active" : "none") +
                ", " + s.Texts.Count + " recent calls");
        }
    }
}
