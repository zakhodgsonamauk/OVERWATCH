using System.Collections.Generic;
using System.Linq;
using Overwatch.Game;

namespace Overwatch.Comms
{
    internal sealed partial class CommsDirector
    {
        private (int Aircraft, string Tower, float PromptAt) _departureConfirmation;

        private void HandleMicrophoneCommand(Snapshot world, string text, float now, RadioNet net, float capturedAt, uint capturedContact)
        {
            // The source net is latched at PTT, even if the player tunes away while
            // recognition is in progress. Monitoring never permits command execution.
            if (net == RadioNet.Auto || net == RadioNet.Air || world.Player.Destroyed || world.Player.Ejected) return;
            if (ApiHeard(text, net, now)) { _log.LogInfo("Transcript claimed by a plug-in; no OVERWATCH reply."); return; }
            var targets = new List<string>();
            var ships = new List<string>();
            var resupply = new List<string>();
            var friendlies = new List<string>();
            var knownLosses = new List<string>();
            var otherFlights = new List<string>();
            string assigned = null;
            bool recentNavalExchange = false;
            uint assignedId = SharedActiveTarget;
            _groundSupport.AddRecognitionTargets(targets);
            if (_naval != null)
            {
                foreach (var ship in _naval.Ships)
                {
                    if (ship.Closed || ship.Resolved || NavalEvidence.Current.Dead.Contains(ship.Id)) continue;
                    ships.Add(ship.Callsign);
                    if (ship.Pending || ship.Accepted) targets.Add(ship.Callsign);
                    if (OpenResupply(ship, world, out _) || _resupplyTask.Active && ship.Id == _resupplyTask.Ship) resupply.Add(ship.Callsign);
                    if (ship.Id == assignedId)
                    {
                        assigned = ship.Callsign;
                        recentNavalExchange = ship.Accepted && ship.AckHeard &&
                            ship.LastSupportAcknowledgedAt <= capturedAt && capturedAt <= now &&
                            now - ship.LastSupportAcknowledgedAt <= 20;
                    }
                }
            }
            MultiplayerRadio.AddSpeechTargets(targets, ships);
            foreach (var unit in world.UnitLifecycles)
            {
                if (!unit.IsFriendly || unit.IsPlayer) continue;
                string id = FriendlyTacticalRegistry.Current.UnitCallsign(unit.Id);
                if (string.IsNullOrEmpty(id)) continue;
                if (unit.Disabled || IsKnownDestroyed(unit.Id))
                {
                    if (!unit.IsAircraft) knownLosses.Add(id);
                    continue;
                }
                if (unit.IsShip) ships.Add(id);
                if (unit.IsAircraft) otherFlights.Add(id);
                else friendlies.Add(id);
            }
            if (assigned == null && assignedId != 0)
                assigned = _groundSupport.SharedGroups.FirstOrDefault(g => g.Id == assignedId)?.Callsign;
            int aircraft = world.Player.AircraftInstanceId;
            string player = _config.EffectivePlayerCallsign;
            string towerStation = RadioNetPanel.TowerStation;
            string arrivalField = null, previousArrivalController = null;
            if (net == RadioNet.Tower && !world.Player.Grounded)
            {
                if (_approachContact && ApproachDestination(world, out var landingSite))
                {
                    arrivalField = landingSite.Name;
                    string previous = TowerControlWorld.Session.PreviousKey;
                    if (TowerControlWorld.Current?.Site.Id == landingSite.InstanceId && previous != null &&
                        previous.StartsWith(TowerAirspacePolicy.Prefix, System.StringComparison.Ordinal) &&
                        TowerControlWorld.CanHear(previous, RadioEventType.TowerSectorHandoff))
                        previousArrivalController = previous;
                }
                else if (_towerProcedure.Arrival && _towerProcedure.AircraftId == aircraft &&
                    (_towerProcedure.Stage == TowerProcedureStage.Inbound || _towerProcedure.Stage == TowerProcedureStage.FinalPending))
                    arrivalField = world.FriendlyAirbases.FirstOrDefault(site => site.InstanceId == _towerProcedure.AirbaseId).Name;
            }
            bool checkInConfirmation = _awaitingAwacsCheckIn && _clarifyAircraft == aircraft &&
                RadioConfirmationIsCurrent(_confirmCheckInUntil, capturedAt, now);
            bool casConfirmation = _clarifyAircraft == aircraft &&
                RadioConfirmationIsCurrent(_clarifyCasUntil, capturedAt, now);
            bool taskingConfirmation = net == RadioNet.Command &&
                _taskingChoices?.CanReply(world, capturedAt, now, RadioConfirmationLifetime) == true;
            string lastSupport = _groundSupport.LiveLastHeard(capturedAt, now);
            var context = new RadioCommandContext
            {
                Net = net,
                Player = player,
                Controller = _config.AwacsCallsign.Value,
                Tower = towerStation,
                ArrivalField = arrivalField,
                PreviousArrivalController = previousArrivalController,
                HasSelectedContact = SelectedContactUnchanged(world, capturedContact) && !IsKnownDestroyed(capturedContact),
                RepeatExpected = _stationTransmissionHistory.CanResolveFollowup(
                    net == RadioNet.Tower ? VoiceStation.Tower : VoiceStation.Awacs,
                    net == RadioNet.Tower ? towerStation : _config.AwacsCallsign.Value, capturedAt, now),
                ConfirmDepartureMode = net == RadioNet.Tower && CanReplyToDepartureMode(world, capturedAt, now),
                ConfirmDeparture = net == RadioNet.Tower && world.Player.Grounded && !string.IsNullOrEmpty(towerStation) &&
                    _departureConfirmation.Aircraft == aircraft && _departureConfirmation.Tower == towerStation &&
                    _departureConfirmation.PromptAt < capturedAt && capturedAt <= now && now - _departureConfirmation.PromptAt <= 15,
                Support = targets,
                Ships = ships,
                Resupply = resupply,
                Friendlies = friendlies,
                LostFriendlies = knownLosses,
                OtherFlights = otherFlights,
                Objectives = world.Objectives.Where(o => o.HasPosition && !string.IsNullOrWhiteSpace(o.Name)).Select(o => o.Name),
                Tracks = world.Contacts.Where(contact => contact.Observed && !contact.IsMissile)
                    .Select(contact => FriendlyTacticalRegistry.Current.UnitCallsign(contact.Id)).Where(name => !string.IsNullOrEmpty(name)),
                Grounded = world.Player.Grounded,
                VerticalCapable = world.Player.VerticalOperationsSupported,
                CanRecover = PlayerRecoveryPolicy.Nearest(world, out _),
                OnRunway = world.FriendlyAirbases.Any(field => field.Runways != null && field.Runways.Any(runway => runway.PlayerOnRunway)),
                HasMayday = _playerRecovery.Same(world),
                RecoveryFieldUsable = !_playerRecovery.Same(world) || _playerRecovery.Field == 0 ||
                    world.FriendlyAirbases.Any(site => site.InstanceId == _playerRecovery.Field && PlayerRecoveryPolicy.Usable(world, site)),
                LastHeardSupport = lastSupport,
                CounterBatteryOffer = net == RadioNet.Command ? _groundSupport.RecentCounterBatteryOffer(world, lastSupport) : null,
                StrikeOffer = _config.StrikeOpportunities.Value && _operations.HeardCurrentOffer(aircraft, capturedAt, now) &&
                    !world.UnitLifecycles.Any(unit => unit.Id == _operations.OfferedTarget && unit.Disabled),
                CasualAvailable = now >= _nextCasualReply,
                CheckInExpected = _awaitingAwacsCheckIn,
                ConfirmCheckIn = checkInConfirmation,
                ConfirmCas = casConfirmation,
                ConfirmTasking = taskingConfirmation,
                CopyExpected = net == RadioNet.Tower ? _readbacks.Count > 0 || _towerReplyContext.IsCurrent(aircraft, now) :
                    checkInConfirmation || casConfirmation || taskingConfirmation,
                TowerReady = _towerReplyContext.IsCurrent(aircraft, now),
                CounterBattery = _groundSupport.HasCounterBatteryAssignment,
                BrokenArrow = _groundSupport.HasBrokenArrowAssignment,
                BrokenArrowCallsign = _groundSupport.LiveBrokenArrowCallsign,
                Assigned = assigned,
                ResupplyAssigned = _resupplyTask.Active ? _resupplyTask.Callsign : null,
                RecentNavalExchange = recentNavalExchange,
                RecentGroundExchange = _groundSupport.RecentAssignedExchange(assignedId, capturedAt, now),
                AssignedNaval = _naval != null && _naval.ActiveTask || _resupplyTask.Active,
                HasAssignment = assignedId != 0 || _missionTask.Active || _groundSupport.HasActiveTask
            };
            var decision = DeterministicRadio.Decide(text, context);
            if (net == RadioNet.Tower && decision.Action != "ignore") _departureConfirmation = default;
            _log.LogInfo("Deterministic radio: " + net + " " + decision.Action + " " + decision.Family);
            // A confirmation of an existing assignment should never reserve a new
            // multiplayer lease or reassign an assist whose exchange has ended.
            if (decision.Family == "assist_confirm_same" || decision.Family == "ground_assist_confirm")
            {
                if (assignedId != 0 && assignedId == SharedActiveTarget && assigned == decision.Target)
                {
                    if (context.AssignedNaval && context.ResupplyAssigned == null)
                        _naval?.Handle(decision.Words, player);
                    else if (!context.AssignedNaval) _groundSupport.ConfirmAssignedSupport(world, assignedId, now);
                }
                return;
            }
            if (decision.Family == "ship_status_direct" || decision.Family == "ship_radio_check")
            {
                _naval?.Handle(decision.Words, player);
                return;
            }
            if (decision.Family == "tower_departure_mode")
            {
                if (System.Enum.TryParse<TowerDepartureMode>(decision.Target, out var mode))
                    SelectDepartureMode(world, player, mode);
                return;
            }
            if (decision.Action == "readback")
            {
                if (SpokenTowerReadbacksEnabled())
                {
                    var intent = VoiceIntentParser.Parse(decision.Words, context.Controller, player);
                    _readbacks.TryHandle(decision.Words, intent, now);
                    return;
                }
                var result = _towerAcknowledgement.Match(decision.Words, aircraft, player, net, now, strictHandoff: true);
                if (result == TowerAcknowledgementResult.WrongRunway)
                    QueueVoiceResponse(RadioRole.Tower, RadioEventType.VoiceCommandResponse, "tower_readback_incorrect", VoiceSlots(player), now);
                return;
            }
            if (decision.Words != null)
            {
                if (net == RadioNet.Command && decision.Action == "execute" && decision.Family != "repeat_last")
                {
                    if (decision.Family != "task_role_confirm" || VoiceIntentParser.Parse(decision.Words, context.Controller, player).Kind == VoiceIntentKind.SetMissionRole)
                        _clarifyCasUntil = 0;
                    if (decision.Family != "check_in_confirm") _confirmCheckInUntil = 0;
                    if (decision.Family != "tasking_options") _taskingChoices = null;
                }
                HandleVoiceCommand(world, decision.Words, now, true, net, commandSource: "deterministic-speech");
                return;
            }
            if (net == RadioNet.Tactical || (decision.Action != "clarify" && decision.Action != "unavailable")) return;
            bool tower = net == RadioNet.Tower;
            if (ApiUnmatched(text, net, tower ? VoiceStation.Tower : VoiceStation.Awacs, now)) { _log.LogInfo("Unmatched transcript claimed by a plug-in; no unable or say-again reply."); return; }
            if (tower && _config.VoiceShowRecognizedText.Value)
                _output.ShowSubtitle(RadioRole.Player, text, 4);
            if (tower && decision.Family == "tower_departure_request" && context.Grounded)
            {
                _departureConfirmation = (aircraft, towerStation, now);
                _output.ShowSubtitle(RadioRole.System, "Confirm with “affirmative” or “Tower, request departure.”", 6);
            }
            QueueVoiceResponse(tower ? RadioRole.Tower : RadioRole.Awacs, RadioEventType.VoiceCommandResponse,
                decision.Action == "clarify" ? (tower ? "say_again_tower" : "say_again_awacs") :
                (tower ? "tower_unable" : "awacs_unable"), VoiceSlots(player), now);
        }

        internal static bool RadioConfirmationIsCurrent(float until, float capturedAt, float now) =>
            until > 0 && until - RadioConfirmationLifetime <= capturedAt && capturedAt <= now && now < until;

        internal static bool SelectedContactUnchanged(Snapshot world, uint capturedContact) =>
            capturedContact != 0 && world.HasSelectedTarget && world.SelectedTarget.Id == capturedContact &&
            !world.SelectedTarget.IsMissile && world.Contacts.Any(contact => contact.Id == capturedContact && contact.Observed && !contact.IsMissile);

        private void RespondNamedTrack(Snapshot world, string words, float now, string callsign)
        {
            var contacts = world.Contacts.Where(contact => contact.Id != 0 && contact.Observed && !contact.IsMissile &&
                !IsKnownDestroyed(contact.Id)).ToArray();
            var name = DeterministicRadio.ResolveTrack(words, contacts.Select(contact => FriendlyTacticalRegistry.Current.UnitCallsign(contact.Id)));
            if (name != null)
            {
                foreach (var contact in contacts)
                {
                    if (FriendlyTacticalRegistry.Current.UnitCallsign(contact.Id) != name) continue;
                    QueueContact(world, contact, RadioEventType.VectorToTarget, "awacs_vector", VoiceResponsePriority,
                        5f, 0f, force: true, callsignOverride: callsign);
                    return;
                }
            }
            QueueVoiceResponse(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, "awacs_no_target", VoiceSlots(callsign), now);
        }
    }
}
