using System;
using System.Collections.Generic;
using System.Linq;
using Overwatch.Game;
using Overwatch.Speech;
using UnityEngine;

namespace Overwatch.Comms
{
    internal sealed partial class GroundSupportCoordinator
    {
        internal void AppendMapTasks(Snapshot s, List<MapTaskRow> rows)
        {
            var emergency = _brokenEmergency;
            if (emergency != null && !emergency.Closed)
                rows.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.BrokenArrow, emergency.CallerId),
                    Kind = MapTaskKind.BrokenArrow, TargetId = emergency.CallerId, Callsign = emergency.Caller,
                    Title = "BROKEN ARROW / " + emergency.Caller, Description = "Airfield defense: " + emergency.ObjectiveName + ". Immediate air support requested.",
                    Position = emergency.Position, HasPosition = MapTaskBoardPolicy.Finite(emergency.Position), Assigned = emergency.Accepted, Priority = 3 });
            if (_counterBattery.Active)
                rows.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.CounterBattery, _counterBattery.RequesterId),
                    Kind = MapTaskKind.CounterBattery, TargetId = _counterBattery.RequesterId, Callsign = _counterBattery.RequesterCallsign,
                    Title = "COUNTER-BATTERY / " + _counterBattery.RequesterCallsign,
                    Description = _counterBattery.Phase == CounterBatteryPhase.Searching ? "Locate the firing units. Suspected search area; target position remains unconfirmed." : "Enemy artillery located. Assigned tracks available in the briefing.",
                    Position = _counterBattery.SearchCenter, HasPosition = _counterBattery.HasSearchArea && MapTaskBoardPolicy.Finite(_counterBattery.SearchCenter), Assigned = true, Priority = 2 });
            foreach (var group in _groups)
            {
                if (group.Closed || group.Resolved || !group.Pending && !group.Accepted || !HasCurrentSpeaker(group)) continue;
                if (emergency != null && !emergency.Closed && emergency.CallerId == group.Id || _counterBattery.Active && _counterBattery.RequesterId == group.Id) continue;
                bool indirect = CounterBatterySources(s, group).Count > 0;
                MapTaskKind kind = indirect ? MapTaskKind.CounterBattery : MapTaskKind.Assist;
                rows.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(kind, group.Id), Kind = kind, TargetId = group.Id,
                    Callsign = group.Callsign, Title = (indirect ? "COUNTER-BATTERY / " : "ASSIST / ") + group.Callsign,
                    Description = indirect ? "Unit under artillery fire. Request a counter-battery search and strike task." : "Requesting support: " + (string.IsNullOrWhiteSpace(group.AttackerDescription) ? "hostile attack" : group.AttackerDescription) + ".",
                    Position = group.Position, HasPosition = MapTaskBoardPolicy.Finite(group.Position), Assigned = group.Accepted,
                    Priority = Math.Min(2, Math.Max(0, group.Delivery.Stage(s.Time))), Age = Math.Max(0, s.Time - group.LastAttackAt) });
            }
        }
    }

    internal sealed partial class CommsDirector
    {
        private uint _mapTaskTarget;
        private uint[] _mapTaskTargets;

        internal MapTaskBoardState ReadMapTasks(Snapshot s)
        {
            var board = new MapTaskBoardState { Mission = s?.MissionInstanceId ?? 0, Aircraft = s?.Player.AircraftInstanceId ?? 0,
                Player = _config.EffectivePlayerCallsign, LocalPlayer = MultiplayerRadio.Active ? MultiplayerRadio.LocalId : 0 };
            if (s == null || !s.InMission || !_config.Enabled.Value || s.Mode == GameMode.Editor) { board.Notice = "No active mission."; return board; }
            board.CanCommand = s.Player.Valid && !s.Player.Destroyed && !s.Player.Ejected && MapTaskBoardPolicy.Finite(s.Player.Position);
            if ((s.Mode == GameMode.MultiplayerClient || s.Mode == GameMode.MultiplayerHost) && _config.MultiplayerSync.Value && !MultiplayerRadio.Active)
            { board.CanCommand = false; board.Notice = "Waiting for host radio synchronization."; }
            else if (MultiplayerRadio.Active && !PlayerRadioIdentity.Delivered)
            { board.CanCommand = false; board.Notice = "Contact Tower for clearance delivery and your callsign."; }
            else if (!board.CanCommand) board.Notice = "Select an aircraft to request tasking.";
            board.RequestPending = MultiplayerRadio.TaskRequestPending;
            _groundSupport.AppendMapTasks(s, board.Rows);
            if (_naval != null) foreach (var ship in _naval.Ships)
            {
                if (ship.Closed || ship.Resolved || !ship.Pending && !ship.Accepted || !NavalEvidence.Current.Alive(ship.Id, s.Time)) continue;
                if (!NavalEvidence.Current.Ships.TryGetValue(ship.Id, out var fact)) continue;
                board.Rows.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.Naval, ship.Id), Kind = MapTaskKind.Naval,
                    TargetId = ship.Id, Callsign = ship.Callsign, Title = "NAVAL SUPPORT / " + ship.Callsign,
                    Description = ship.Accepted&&!NavalTestCoordinator.HasCurrentTargets(ship) ? "Attacker tracks unconfirmed. Proceed to this ship and investigate; targets follow when identified." : "Ship requesting support against hostile attack. Target information follows on acceptance.",
                    Position = fact.Position, HasPosition = MapTaskBoardPolicy.Finite(fact.Position), Assigned = ship.Accepted,
                    Priority = Math.Min(2, Math.Max(0, ship.Peak)), Age = Math.Max(0, s.Time - fact.LastAttack) });
            }
            if (_missionTask.Active)
                board.Rows.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.Mission, _missionTask.KeyId), Kind = MapTaskKind.Mission,
                    TargetId = _missionTask.TargetId, TargetIds = _missionTask.TargetIds.ToArray(), Role = _missionTask.Role, Callsign = _config.AwacsCallsign.Value,
                    Title = MissionTaskCoordinator.Name(_missionTask.Role).ToUpperInvariant(), Description = _missionTask.Label,
                    Position = _missionTask.Position, HasPosition = MapTaskBoardPolicy.Finite(_missionTask.Position), Assigned = true, Priority = 1 });
            AppendResupplyTasks(s,board.Rows);
            AppendAreaMissionRows(board.Rows);
            if (!Overwatch.Api.ApiHub.ExternalAuthority) AppendMissionOpportunities(s, board.Rows);
            foreach (var row in board.Rows)
            {
                row.Title = MapTaskBoardPolicy.Clean(row.Title, 72); row.Callsign = MapTaskBoardPolicy.Clean(row.Callsign, 48);
                row.Description = MapTaskBoardPolicy.Clean(row.Description, 240);
                row.DistanceM = row.HasPosition && s.Player.Valid ? GPos.Distance2D(s.Player.Position, row.Position) : float.MaxValue;
                if (row.Kind != MapTaskKind.Mission)
                {
                    row.OwnerId = MultiplayerRadio.MapTaskOwner(row.TargetId);
                    row.OwnerName = MultiplayerRadio.MapOwnerName(row.OwnerId);
                    row.OwnedElsewhere = row.OwnerId != 0 && row.OwnerId != board.LocalPlayer;
                    if (row.OwnedElsewhere) row.Assigned = false;
                    row.Awaiting = row.OwnerId != 0 && row.OwnerId == board.LocalPlayer && !row.Assigned;
                }
                if (row.Kind == MapTaskKind.Mission)
                {
                    var contract = MultiplayerRadio.MissionFor(row.TargetId);
                    if (contract != null)
                    {
                        row.OwnerId = contract.Members.Keys.OrderBy(id=>id).FirstOrDefault();
                        row.OwnerName = MultiplayerRadio.MapOwnerName(row.OwnerId);
                        row.OwnedElsewhere = !contract.Members.ContainsKey(board.LocalPlayer);
                        row.Awaiting = contract.Members.Count == 0;
                        if (row.OwnedElsewhere) row.Assigned = false;
                    }
                }
                row.Track = FriendlyTacticalRegistry.Current.UnitCallsign(row.TargetId);
                if (row.Kind == MapTaskKind.Mission && string.IsNullOrEmpty(row.Track))
                    foreach (var unit in s.UnitLifecycles) if (unit.Id == row.TargetId) { row.Track = FriendlyTacticalRegistry.Current.EnsureHostileTrack(unit); break; }
                if(row.Kind==MapTaskKind.Mission&&row.TargetIds!=null&&row.TargetIds.Length>1){
                    var tracks=new List<string>();foreach(uint id in row.TargetIds)foreach(var unit in s.UnitLifecycles)if(unit.Id==id&&!unit.Disabled){string track=FriendlyTacticalRegistry.Current.EnsureHostileTrack(unit);if(track!=null)tracks.Add(track);break;}
                    row.Description=MapTaskBoardPolicy.Clean(row.Description+" "+string.Join(", ",tracks.ToArray()),240);
                }
                else if (row.Kind == MapTaskKind.Mission && !string.IsNullOrEmpty(row.Track) && row.Track.StartsWith("Track ", StringComparison.OrdinalIgnoreCase)) row.Title += " / " + row.Track.ToUpperInvariant();
            }
            board.Rows.Sort(MapTaskBoardPolicy.Compare);
            return board;
        }

        void AppendMissionOpportunities(Snapshot s, List<MapTaskRow> rows)
        {
            if (!s.Player.Valid || _config.AwacsCallsign.Value == null) return;
            var candidates = new List<MapTaskRow>(); var seen = new HashSet<uint>();
            if (_missionTask.Active) foreach(uint id in _missionTask.TargetIds) seen.Add(id);
            foreach (var contact in s.Contacts)
            {
                if (seen.Contains(contact.Id)) continue;
                UnitLifecycleInfo unit = default(UnitLifecycleInfo);
                foreach (var u in s.UnitLifecycles) if (u.Id == contact.Id) { unit = u; break; }
                var role = MapTaskBoardPolicy.SuggestedRole(unit, contact);
                if (!MapTaskBoardPolicy.MissionEligible(s, contact, role)) continue;
                seen.Add(contact.Id);
                candidates.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.Mission, contact.Id), Kind = MapTaskKind.Mission,
                    TargetId = contact.Id, Role = role, Callsign = _config.AwacsCallsign.Value, Title = MissionTaskCoordinator.Name(role).ToUpperInvariant(),
                    Description = "Known contact: " + (string.IsNullOrWhiteSpace(contact.DisplayName) ? "hostile target" : contact.DisplayName) + ". Request this target from Overwatch.",
                    Position = contact.Position, HasPosition = true, DistanceM = GPos.Distance2D(s.Player.Position, contact.Position) });
            }
            foreach (var emitter in s.RadarEmitters)
            {
                if (seen.Contains(emitter.Id) || !MapTaskBoardPolicy.KnownMissionTarget(s, FlightMissionRole.Sead, emitter.Id)) continue;
                seen.Add(emitter.Id);
                candidates.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.Mission, emitter.Id), Kind = MapTaskKind.Mission,
                    TargetId = emitter.Id, Role = FlightMissionRole.Sead, Callsign = _config.AwacsCallsign.Value, Title = "SEAD",
                    Description = "Known radar emitter: " + (emitter.DisplayName ?? "hostile radar") + ". Request suppression tasking.",
                    Position = emitter.Position, HasPosition = true, DistanceM = GPos.Distance2D(s.Player.Position, emitter.Position) });
            }
            candidates=MapMissionGrouping.Fold(s,candidates);
            for (int i = 0; i < candidates.Count && i < MapTaskBoardPolicy.MaxMissionRows; i++) rows.Add(candidates[i]);
        }

        internal bool RequestMapTask(Snapshot s, MapTaskRequest request, out string message)
        {
            var current = ReadMapTasks(s); message = null;
            if (!MapTaskBoardPolicy.SameScope(current, request)) { message = current.Notice ?? "Aircraft or mission changed. Refresh the task board."; return false; }
            if (current.RequestPending && request.Action != MapTaskAction.Cancel) { message = "A support reservation is already awaiting the host."; return false; }
            MapTaskRow selected = null; foreach (var row in current.Rows) if (row.Key == request.Key) { selected = row; break; }
            if (selected == null) { message = "That task has closed or its contact is no longer current."; return false; }
            if (request.Action == MapTaskAction.Join && !MapTaskBoardPolicy.CanJoin(selected)) { message = "Only an existing shared mission can be joined."; return false; }
            if (selected.OtherOwner && request.Action != MapTaskAction.Join) { message = "Assigned to " + (selected.OwnerName ?? "another aircraft") + ". Your current task is unchanged."; return false; }
            string callsign = _config.EffectivePlayerCallsign;
            if (request.Action == MapTaskAction.Cancel)
            {
                if (!selected.Assigned) { message = "Only your current assignment can be cancelled."; return false; }
                HandleVoiceCommand(s, _config.AwacsCallsign.Value + ", " + callsign + ", cancel my task.", s.Time, true, RadioNet.Command,commandSource:"task-board");
                MultiplayerRadio.RefreshMapTaskLease(); message = "Task cancellation sent."; return true;
            }
            if (selected.Kind == MapTaskKind.NavalResupply)
            {
                if (request.Action == MapTaskAction.Brief)
                {
                    if (!selected.Assigned) { message = "Accept this resupply task first."; return false; }
                    HandleNavalResupply(s, "Overwatch, " + callsign + ", send targets", new VoiceIntent { Station = VoiceStation.Awacs });
                    message = "Resupply briefing requested."; return true;
                }
                if (!MapTaskBoardPolicy.CanAccept(selected)) { message = "That resupply task is assigned or pending."; return false; }
                HandleVoiceCommand(s, "Overwatch, " + callsign + ", inbound to resupply " + selected.Callsign + ".",
                    s.Time, true, RadioNet.Command, commandSource: "task-board");
                bool accepted = _resupplyTask.Active && _resupplyTask.Ship == selected.TargetId;
                message = accepted ? "Resupply accepted." : MultiplayerRadio.TaskRequestPending ?
                    "Awaiting host reservation." : "Resupply could not be assigned. Previous task retained.";
                return accepted || MultiplayerRadio.TaskRequestPending;
            }
            if (request.Action == MapTaskAction.Brief)
            {
                if (!selected.Assigned) { message = "Accept the task before requesting its briefing."; return false; }
                if (selected.Kind == MapTaskKind.Naval) _naval?.Handle(_config.AwacsCallsign.Value + ", " + callsign + ", " + selected.Callsign + ", send targets.", callsign);
                else if (selected.Kind == MapTaskKind.Assist && !_groundSupport.TryCasBrief(s)) _groundSupport.RespondVector(s, selected.Callsign, s.Time, callsign);
                else if (selected.Kind == MapTaskKind.Mission && !_config.CasBriefings.Value) RespondVector(s, s.Time, callsign);
                else if (selected.Kind != MapTaskKind.Assist) RespondCasBrief(s, callsign);
                message = "Briefing requested on Command."; return true;
            }
            if (request.Action != MapTaskAction.Join && !MapTaskBoardPolicy.CanAccept(selected)) { message = selected.Assigned ? "You are already assigned to this task." : "This task is being reserved."; return false; }
            if (selected.Kind == MapTaskKind.Mission)
            {
                if (!MapTaskBoardPolicy.KnownMissionTarget(s, selected.Role, selected.TargetId)) { message = "That target is no longer available. Your current task is unchanged."; return false; }
                _mapTaskTarget = selected.TargetId; _mapTaskTargets=selected.TargetIds;
                _joiningMission = request.Action == MapTaskAction.Join;
                try { RespondMissionRoleCheckIn(s, selected.Role, s.Time, callsign); }
                finally { _mapTaskTarget = 0; _mapTaskTargets=null; _joiningMission = false; }
                MultiplayerRadio.RefreshMapTaskLease();
                bool accepted = _missionTask.Active && _missionTask.TargetId == selected.TargetId;
                message = MultiplayerRadio.MissionRequestPending ? "Request sent. Awaiting host mission reservation." : accepted ? "Assignment accepted. Overwatch briefing queued on Command." : "Overwatch could not assign that target.";
                return accepted || MultiplayerRadio.MissionRequestPending;
            }
            string words = selected.Callsign + ", " + callsign + ", inbound to assist";
            if (selected.Kind == MapTaskKind.CounterBattery) words += ", accepting counter battery task";
            HandleVoiceCommand(s, words + ".", s.Time, true, RadioNet.Command,commandSource:"task-board");
            message = MultiplayerRadio.TaskRequestPending ? "Request sent. Awaiting host reservation." : SharedActiveTarget == selected.TargetId ? "Support accepted. Briefing queued on Command." : "Request sent to Overwatch.";
            return true;
        }

    }

    internal static partial class MultiplayerRadio
    {
        internal static bool TaskRequestPending => _pendingText != null || MissionRequestPending;
        internal static uint MapTaskOwner(uint id)
        {
            if (!Active || id == 0) return 0;
            if (_host) return Ledger.Claims.TryGetValue(id, out var claim) ? claim.Owner : 0;
            return Offers.TryGetValue(id, out var offer) ? offer.Owner : 0;
        }
        internal static string MapOwnerName(uint id) => id == 0 ? null : _playerCallsigns.Name(id) ?? "another aircraft";
        internal static void RefreshMapTaskLease()
        {
            if (!Active) return;
            uint id = _director?.SharedActiveTarget ?? 0;
            if (_host) { Ledger.Lease(LocalId, id, Time.unscaledTime); OwnershipChanged(); }
            else SendHost(MpKind.Lease, writer => writer.Write(id));
        }
    }
}
