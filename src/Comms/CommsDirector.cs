using System.Collections.Generic;
using System.Linq;
using System.Text;
using BepInEx.Logging;
using Overwatch.Game;
using Overwatch.Speech;
using UnityEngine;

namespace Overwatch.Comms
{
    internal sealed partial class CommsDirector : IGroundSupportCalloutSink, IStartupGateContext
    {
        private const int StableTicksRequired = 2;
        private const float DuplicateWindowSeconds = 60f;
        private const float PictureSuppressAfterContactSeconds = 20f;
        private const float MinDisplaySeconds = 3f;
        private const float MaxDisplaySeconds = 10f;
        private const float ReadBaseSeconds = 1.25f;
        private const float ReadSecondsPerWord = 0.38f;
        private const float ApproachResetDistanceM = 35000f;
        private const float ApproachCallDistanceM = 16000f;
        private const float ApproachRequiredInboundSeconds = 22f;
        private const float ApproachHeadingToleranceDeg = 75f;
        private const float ApproachInboundGraceSeconds = 6f;
        private const float ApproachMaxAltitudeAglM = 3500f;
        private const float ApproachCloseRangeM = 12000f;
        private const float ApproachMinClosingMeters = 15f;
        private const float CloseTargetBearingOmitMeters = 2f * 1852f;
        private const float VectorSuppressDistanceM = 4000f;
        private const float PlayerWeaponDuplicateSeconds = 1.5f;
        private const float PlayerGunsDuplicateSeconds = 5f;
        private const float PlayerWeaponReleaseSeconds = 2f;
        private const float PlayerDefensiveDuplicateSeconds = 6f;
        private const float MissileInterruptDebounceSeconds = 2.5f;
        private const float MissileRoutineSuppressSeconds = 8f;
        private const float NearAirbaseMinimumM = 1500f;
        private const float NearAirbaseRadiusBufferM = 2500f;
        private const float RtbFuelBingoFraction = 0.18f;
        private const float RtbVectorMinDistanceM = 18000f;
        private const float RtbVectorMaxDistanceM = 90000f;
        private const float RtbVectorHeadingToleranceDeg = 55f;
        private const float RtbVectorRequiredInboundSeconds = 18f;
        private const float RtbVectorInboundGraceSeconds = 6f;
        private const float RtbVectorMinClosingMeters = 20f;
        private const float RtbVectorCooldownSeconds = 90f;
        private const int MaxTransmissionsPerTick = 4;
        internal const int VoiceResponsePriority = 60;
        private const float VoiceResponseDuplicateWindowSeconds = 2f;
        private const int BattlefieldChatterPriority = 10;
        private readonly Config _config;
        private readonly IRadioOutput _output;
        private readonly ManualLogSource _log;
        private readonly PhraseEngine _phrases;
        private readonly List<RadioEvent> _patchedEvents = new List<RadioEvent>(16);
        private readonly TransmissionQueue _queue = new TransmissionQueue(DuplicateWindowSeconds);
        private readonly HashSet<uint> _announcedContacts = new HashSet<uint>();
        private readonly HashSet<uint> _warnedMissiles = new HashSet<uint>();
        private readonly HashSet<uint> _announcedPlayerKills = new HashSet<uint>();
        private readonly HashSet<uint> _announcedDestroyedUnits = new HashSet<uint>();
        private readonly Dictionary<uint, bool> _lastDisabledState = new Dictionary<uint, bool>(256);
        private readonly Dictionary<uint, ContactInfoRecord> _contactInfoLog = new Dictionary<uint, ContactInfoRecord>(64);
        private readonly Dictionary<string, float> _heldPlayerWeaponCalls = new Dictionary<string, float>(8);
        private readonly HashSet<string> _playerWeaponCallsSeenThisTick = new HashSet<string>();
        private readonly List<string> _stalePlayerWeaponCalls = new List<string>(8);
        private readonly StartupRadioGate _startupGate;
        private readonly InboundTracker _approachInbound = new InboundTracker();
        private readonly InboundTracker _rtbInbound = new InboundTracker();
        private readonly TowerReadbackSession _readbacks;
        private readonly BattlefieldChatterFeed _chatter;
        private readonly System.Func<bool> _radioIdleForChatter;
        private readonly System.Func<bool> _combatChatterAdmission;
        private bool _loggedFriendlyWeaponEvent;
        private readonly GroundSupportCoordinator _groundSupport;
        private readonly StationTransmissionHistory _stationTransmissionHistory = new StationTransmissionHistory();

        private int _aircraftInstanceId;
        private int _homeAirbaseInstanceId;
        private bool _homeAirbaseIsCarrier;
        private bool? _stableGrounded;
        private int _groundedTicks;
        private int _airborneTicks;
        private bool _takeoffClearanceAnnounced;
        private bool _airborneAnnounced;
        private bool _awaitingAwacsCheckIn;
        private float _checkInReminderDue = float.PositiveInfinity;
        private bool _checkedInThisSortie;
        private bool _approachAnnounced;
        private bool _finalAnnounced;
        private bool _landedAnnounced;
        private bool _successfulAirportLanding;
        private bool _ejectionAnnounced;
        private bool _destroyedAudioStopped;
        private bool _mpClientLogged;
        readonly RadioSessionEpoch _sessionEpoch=new RadioSessionEpoch();
        private bool _rtbFuelAnnounced;
        private bool _routineAwacsQuiet;
        private AwacsTrafficMode _awacsTrafficMode;
        private FlightMissionRole _flightMissionRole;
        private float _nextSnapshotLogTime;
        private float _suppressPictureUntil;
        private float _suppressRoutineAwacsUntil;
        private float _lastMissileWarnAt = float.NegativeInfinity;
        private bool _sessionActive;
        private readonly OperationalRadio _operations = new OperationalRadio();
        private readonly MissionTaskCoordinator _missionTask = new MissionTaskCoordinator();
        private float _missionTaskGivenAt = float.NegativeInfinity;
        private readonly Dictionary<uint, float> _criticalThreatTimes = new Dictionary<uint, float>();
        private float _nextCriticalThreatAt;

        private readonly RadioConversation _radioConversation=new RadioConversation();
        private float _lastAwacsConversationAt = -100f;
        private int _conversationAircraft;
        private readonly TowerReplyContext _towerReplyContext=new TowerReplyContext();
        private readonly TowerAcknowledgement _towerAcknowledgement=new TowerAcknowledgement();


        public CommsDirector(Config config, IRadioOutput output, ManualLogSource log)
{
    _config = config; _log = log; _output = output;
    _phrases = new PhraseEngine(log);
    _readbacks = new TowerReadbackSession(config, log, output, RespondReadback, ApplyFailedReadbackEffect);
    _startupGate = new StartupRadioGate(config, log, _queue, output, this);
    _groundSupport = new GroundSupportCoordinator(config, log, _queue, output, this);
    _chatter = new BattlefieldChatterFeed(config, PublishAmbient, CancelAmbient);
    _radioIdleForChatter = RoutineAmbientAllowed;
    _combatChatterAdmission = CombatAmbientAllowed;
    if (output is Overwatch.Audio.RadioAudioPlayer playback) playback.SpeechHeard += RecordHeardTransmission;
}
private void RespondReadback(RadioRole role, string key, Dictionary<string, string> fields, float now) =>
    QueueVoiceResponse(role, RadioEventType.VoiceCommandResponse, key, fields, now);
private void CancelAmbient()
{ CancelTransmissions(RadioEventType.FriendlyWeaponCall); CancelTransmissions(RadioEventType.BattlefieldChatter); }
private bool PublishAmbient(string phrase, Dictionary<string, string> fields, float now, uint subject)
{
    if (EasterConversation.IsSpecial(FriendlyTacticalRegistry.Current.AirCallsign(subject))) return false;
    RadioEventType type = phrase == "battlefield_weapon" ? RadioEventType.FriendlyWeaponCall : RadioEventType.BattlefieldChatter;
    return Queue(RadioRole.Game, type, phrase, fields, now, BattlefieldChatterPriority, 3, 0, false, subject);
}
private bool CombatAmbientAllowed()
{
    if (_startupGate.IsActive || _awaitingAwacsCheckIn || _readbacks.Count != 0) return false;
    for (int i = _queue.Count; i > 0;) if (_queue[--i].Priority >= VoiceResponsePriority) return false;
    return true;
}
private bool RoutineAmbientAllowed() => CombatAmbientAllowed() && _queue.Count == 0 && !HasAnyRadioAudioWork();

        // IStartupGateContext — the flight-sequence state and queue queries the startup gate
        // reads, plus the two actions it pushes back through the director.
        bool IStartupGateContext.TakeoffClearanceAnnounced => _takeoffClearanceAnnounced;
        bool IStartupGateContext.AirborneAnnounced => _airborneAnnounced;
        bool IStartupGateContext.AwaitingAwacsCheckIn => _awaitingAwacsCheckIn;

        bool IStartupGateContext.SpokenTowerReadbacksEnabled()
        {
            return SpokenTowerReadbacksEnabled();
        }

        bool IStartupGateContext.IsStartupTakeoffCandidate(Snapshot snapshot)
        {
            return IsStartupTakeoffCandidate(snapshot);
        }

        bool IStartupGateContext.HasQueuedTransmission(RadioEventType type)
        {
            return HasQueuedTransmission(type);
        }

        bool IStartupGateContext.HasQueuedTransmission(RadioRole role)
        {
            return HasQueuedTransmission(role);
        }

        bool IStartupGateContext.HasPendingReadback(TowerReadbackKind kind)
        {
            return _readbacks.Has(kind);
        }

        void IStartupGateContext.QueueHeldWingmanLine(string text, float now, float availableAt)
        {
            QueueText(RadioRole.Game, RadioEventType.InGameComms, text,
                now, 45, 4f, 0f, false, DuplicateWindowSeconds, availableAt);
        }

        void IStartupGateContext.ReleasePendingGroundSupportHails(float now)
        {
            ReleasePendingGroundSupportHails(now);
        }

        /// <summary>A failed (abandoned) readback pushes flight-sequence state back; routing it
        /// through this single handler keeps the cross-subsystem write explicit.</summary>
        private void ApplyFailedReadbackEffect(FailedReadbackEffect effect)
        {
            if (effect == FailedReadbackEffect.CancelDeparture)
            {
                _takeoffClearanceAnnounced = false;
                _towerPermit = null; _towerProcedure.RevokeReadback(); _deckPad.Reset();
                MultiplayerRadio.ReleaseTowerTraffic();
                CancelTransmissions(RadioEventType.TowerTakeoff);
            }
            else if (effect == FailedReadbackEffect.ReopenLandingSequence)
            {
                _towerPermit = null; _towerProcedure.RevokeReadback(); _deckPad.Reset();
                MultiplayerRadio.ReleaseTowerTraffic();
                CancelTransmissions(RadioEventType.TowerFinal);
                _finalAnnounced = false;
                _approachAnnounced = false;
            }
            else if (effect == FailedReadbackEffect.CancelAwacsCheckIn)
            {
                _awaitingAwacsCheckIn = false;
                _checkInReminderDue = float.PositiveInfinity;
            }
        }

        // IGroundSupportCalloutSink — the narrow surface the ground-support coordinator
        // queues and reads through, so its callouts obey the director's dedup and
        // startup-hold rules.
        bool IGroundSupportCalloutSink.QueueCallout(
            RadioRole role,
            RadioEventType type,
            string phraseKey,
            IDictionary<string, string> slots,
            float now,
            int priority,
            float displaySeconds,
            uint subjectId,
            float duplicateWindowSeconds,
            bool bypassStartupHold)
        {
            return Queue(role, type, phraseKey, slots, now, priority, displaySeconds, 0f, false,
                subjectId: subjectId,
                duplicateWindowSecondsOverride: duplicateWindowSeconds,
                bypassStartupHold: bypassStartupHold);
        }

        void IGroundSupportCalloutSink.QueueVoiceResponse(RadioRole role, RadioEventType type, string phraseKey, IDictionary<string, string> slots, float now)
        {
            QueueVoiceResponse(role, type, phraseKey, slots, now);
        }

        void IGroundSupportCalloutSink.CancelVectorCalls()
        {
            CancelVectorCalls();
        }

        bool IGroundSupportCalloutSink.IsKnownDestroyed(uint subjectId)
        {
            return IsKnownDestroyed(subjectId);
        }

        bool IGroundSupportCalloutSink.ShouldHoldStartupAwacs(float now)
        {
            return _startupGate.ShouldHoldAwacs(now, false);
        }

        bool IGroundSupportCalloutSink.SuppressGroundSupportHails()
        {
            return SuppressGroundSupportHails();
        }

        bool? IGroundSupportCalloutSink.StableGrounded => _stableGrounded;

        public void Tick(Snapshot snapshot)
        {
            if (!_config.Enabled.Value)
            {
                _sessionEpoch.Reset();EndSession();
                return;
            }

            if (!MultiplayerRadioPolicy.ClientAllowed(snapshot.Mode,(_config.MultiplayerClientRadio.Value||MultiplayerRadio.ClientSynchronized)))
            {
                if(!_mpClientLogged){_mpClientLogged=true;_log.LogInfo("Multiplayer client radio held: ExperimentalClientRadio is disabled.");}
                _sessionEpoch.Reset();EndSession();return;
            }
            if(snapshot.Mode==GameMode.MultiplayerClient){if(!_mpClientLogged){_mpClientLogged=true;_log.LogInfo("Multiplayer client radio active; synchronization status: "+MultiplayerRadio.Status+".");}}
            else _mpClientLogged=false;
            if (!snapshot.InMission){_sessionEpoch.Reset();EndSession();return;}
            if(_sessionEpoch.Observe(snapshot)){_log.LogInfo("Radio session reset: mission, faction or network role changed.");EndSession();}
            UpdateRadioCongestion(snapshot);

            _sharedSnapshot=snapshot;
            if(PlayerRadioIdentity.Waiting){_queue.Clear();return;}
            ObserveCommandBases(snapshot);

            if(MultiplayerRadio.Host&&(!snapshot.Player.Valid||snapshot.Player.Destroyed||snapshot.Player.Ejected)){TickSharedHostWithoutAircraft(snapshot);return;}
            if (!snapshot.Player.Valid)
            {
                ObserveUncrewedGroundEvents(snapshot);
                // Aircraft changes can briefly leave the host without a local aircraft while
                // the mission itself continues. Suspend output, but retain state keyed to the
                // current airframe (Winchester, mission role, stable flight state). A later valid
                // snapshot resets it only if the authoritative aircraft instance id changed.
                SuspendForMissingPlayer();
                return;
            }

            _sessionActive = true;
            if (!_config.RadioCommandsAvailable)
            {
                _awaitingAwacsCheckIn = false;
                _checkInReminderDue = float.PositiveInfinity;
            }

            if (!SpokenTowerReadbacksEnabled())
            {
                _readbacks.Clear();
                ClearTowerReadbackPrompts();
            }

            FriendlyTacticalRegistry.Current.RolePools=_config.CallsignRolePools.Value;
            FriendlyTacticalRegistry.Current.TypeOverrides=_config.CallsignTypeOverrides.Value;
            FriendlyTacticalRegistry.Current.Update(snapshot, _config.EffectivePlayerCallsign);
            UpdateEasterEggs(snapshot);
            Overwatch.Audio.ProductionCast.Current.Observe(snapshot);
            if (_aircraftInstanceId != snapshot.Player.AircraftInstanceId)
                ResetForAircraft(snapshot.Player.AircraftInstanceId);
            _sortieHome.Observe(snapshot);
            TowerControlWorld.Tick(_config,snapshot);
            UpdateTowerVoiceStation(snapshot);
            UpdateApproachControl(snapshot);
            // Preserve completion notifications discovered while uncrewed: reset the sortie
            // before draining persistent task events, never clear their freshly queued reply.
            _pilotNow=snapshot.Time;
            DrainPatchedEvents(snapshot);
            DrainApi(snapshot);
            UpdateFriendlyFire(snapshot);
            UpdateNuclearBroadcasts(snapshot);

            LogSnapshot(snapshot);
            _startupGate.Begin(snapshot);
            if (DetectPlayerDestroyed(snapshot))
                return;

            DetectDestroyedUnits(snapshot);
            _operations.Observe(snapshot);
            _groundSupport.Mood = _operations.Mood(snapshot.Time);
            _groundSupport.Update(snapshot);
            UpdateNaval(snapshot);UpdateNavalResupply(snapshot);
            var recognitionTargets=new List<string>();_groundSupport.AddRecognitionTargets(recognitionTargets);
            if(_naval!=null)foreach(var ship in _naval.Ships)if(recognitionTargets.Count<24&&!ship.Closed&&!ship.Resolved&&(ship.Pending||ship.Accepted)&&!recognitionTargets.Contains(ship.Callsign))recognitionTargets.Add(ship.Callsign);
            RadioSpeechContext.Set(snapshot,recognitionTargets);
            UpdateTowerIncident(snapshot);
            string taskUpdate = _missionTask.Update(snapshot);
            UpdateMissionCas(snapshot);
            if (taskUpdate != null&&!(_config.CasBriefings.Value&&_missionCas.HasSession&&_missionCas.AllDestroyed)) QueueText(RadioRole.Awacs, RadioEventType.VoiceCommandResponse,
                _config.EffectivePlayerCallsign + ", " + _config.AwacsCallsign.Value + ". " + taskUpdate, snapshot.Time, VoiceResponsePriority, 7f, 0f, false);
            string offer = _operations.UpdateOpportunity(snapshot, _config.EffectivePlayerCallsign, _config.AwacsCallsign.Value,
                _config.StrikeOpportunities.Value && !_groundSupport.HasActiveTask && !_missionTask.Active && !Overwatch.Api.ApiHub.ExternalAuthority);
            if (offer != null)
            {
                uint id = _operations.OfferedTarget;
                int aircraft = snapshot.Player.AircraftInstanceId, mission = snapshot.MissionInstanceId;
                if (QueueText(RadioRole.Awacs, RadioEventType.StrikeOpportunity, offer, snapshot.Time, 40, 7f, 0f, false))
                    GroundSpeechPlayback.Plan(0, offer, new GroundSpeechReceipt
                    {
                        Valid = () => _experienceSnapshot != null && _experienceSnapshot.MissionInstanceId == mission &&
                            _experienceSnapshot.Player.AircraftInstanceId == aircraft && _operations.OfferedTarget == id,
                        OnFinished = () => _operations.MarkOfferHeard(id, aircraft, _experienceSnapshot.Time)
                    });
            }
            GPos strikePosition;
            bool areaMarker = _areaMissions.TryMarker(_missionTask.Active, _missionTaskGivenAt, out var areaPosition, out var areaLabel);
            if (_missionTask.Active && !areaMarker){TacticalTaskVisual.Set(true, _missionTask.Position, _missionTask.Label, 1000);UpdateTaskMapCaption(snapshot);}
            else if (areaMarker) TacticalTaskVisual.Set(true, areaPosition, areaLabel, 1000);
            else if (_operations.TryGetAcceptedPosition(out strikePosition)){TacticalTaskVisual.Set(true, strikePosition, "STRIKE TASK", 1000);TacticalTaskVisual.DescribeMap("Strike task",FormationKind.Generic);}
            else TacticalTaskVisual.Clear();
            _pilotNow=snapshot.Time;
            _chatter.Detect(snapshot);
            UpdateRoutineAwacsQuietState(snapshot);
            DetectContacts(snapshot);
            DetectMissiles(snapshot);
            DetectEjection(snapshot);
            DetectTower(snapshot);
            _startupGate.ReleaseWingmanFallback(snapshot);
            DetectApproach(snapshot);
            UpdateProcedure(snapshot);
            DetectRtb(snapshot);
            DetectVector(snapshot);
            DetectPicture(snapshot);
            _startupGate.TryRelease(snapshot);
            UpdateAwacsCheckInPrompt();
            _chatter.TryQueue(snapshot.Time, _radioIdleForChatter, _combatChatterAdmission);
            UpdateTacticalRoutine(snapshot);
            UpdatePlayerRecovery(snapshot);RefreshPlayerTaskFeedback(snapshot);
            ProcessQueue(snapshot.Time);
        }

        internal void Suspend()
        {
            _sessionEpoch.Reset(); EndSession(); _output.StopAll();
            GroundSpeechPlayback.Clear();
        }

        private void EndSession(bool preserveGroundSupport = false)
{
    bool hadSession = _sessionActive;
    Overwatch.Api.ApiHub.Available = false;
    RadioEventType? retainedAudio = preserveGroundSupport && _successfulAirportLanding ? RadioEventType.TowerLanded : (RadioEventType?)null;
    _sessionActive = false;
    if (!preserveGroundSupport)
    {
        _friendlyFire.Reset(); FriendlyFireTelemetry.Reset();
        _naval?.Reset(); NavalEvidence.Current.Reset(); ResetTowerIncident();
    }
    RadioEventBus.Clear(); ResetSession(preserveGroundSupport);
    if (!hadSession) return;
    if (retainedAudio.HasValue) _output.StopAllExcept(retainedAudio.Value); else _output.StopAll();
}

        private void SuspendForMissingPlayer()
        {
            FriendlyTacticalRegistry.Current.Active = false; TacticalTaskVisual.Clear();
            bool stopOutput = _sessionActive;
            _sessionActive = false;
            _queue.Clear();
            GroundSupportHud.Set(false, default(GPos), null);

            if (!stopOutput)
                return;

            if (_successfulAirportLanding)
                _output.StopAllExcept(RadioEventType.TowerLanded);
            else
                _output.StopAll();
        }

        private void DrainPatchedEvents(Snapshot snapshot)
        {
            _patchedEvents.Clear();_playerWeaponCallsSeenThisTick.Clear();
            RadioEventBus.Drain(_patchedEvents);
            ReleaseStalePlayerWeaponCalls(snapshot.Time);
            foreach(var fact in _patchedEvents)
                if(EventRoutes.TryGetValue(fact.Type,out var consume))consume(this,snapshot,fact);
            _groundSupport.ResolveDestroyedThreats(snapshot.Time);
            ReleaseStalePlayerWeaponCalls(snapshot.Time);
            PromptForMissingTowerReadbacks(snapshot.Time);
        }

        private bool SuppressHeldPlayerWeaponCall(string text,float now)
        {
            bool repeated=_heldPlayerWeaponCalls.TryGetValue(text,out _);
            _heldPlayerWeaponCalls[text]=now;
            _playerWeaponCallsSeenThisTick.Add(text);
            return repeated;
        }

        private void ReleaseStalePlayerWeaponCalls(float now)
        {
            float gap=System.Math.Max(PlayerWeaponReleaseSeconds,System.Math.Min(2f,System.Math.Max(.1f,_config.PollIntervalSeconds.Value))*1.5f);
            var released=_heldPlayerWeaponCalls.Where(pair=>!_playerWeaponCallsSeenThisTick.Contains(pair.Key)&&pair.Value+gap<now).Select(pair=>pair.Key).ToArray();
            foreach(string key in released)_heldPlayerWeaponCalls.Remove(key);
        }

        private void CompleteAssignedTarget(uint id,float now)
        {
            bool casTarget=_config.CasBriefings.Value&&_missionCas.HasSession&&_missionCas.Contains(id);
            if(casTarget)_missionCas.MarkDestroyed(id);
            bool completed=_missionTask.Destroyed(id);
            completed=_operations.Destroyed(id)||completed;
            if(!completed)return;
            TacticalTaskVisual.Clear();
            if(casTarget)return;
            QueueText(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,
                _config.EffectivePlayerCallsign+", "+_config.AwacsCallsign.Value+". Assigned target destroyed. Task complete.",now,VoiceResponsePriority,7f,0f,false,bypassStartupHold:true);
        }
        private void DetectDestroyedUnits(Snapshot snapshot)
        {
            foreach(var lifecycle in snapshot.UnitLifecycles)
            {
                if(lifecycle.IsPlayer||lifecycle.IsMissile||lifecycle.Id==0)continue;
                bool fell=_lastDisabledState.TryGetValue(lifecycle.Id,out bool before)&&!before&&lifecycle.Disabled;
                _lastDisabledState[lifecycle.Id]=lifecycle.Disabled;
                if(!fell)continue;
                CompleteAssignedTarget(lifecycle.Id,snapshot.Time);
                _groundSupport.HandleAttackerDestroyed(lifecycle.Id);
                _groundSupport.HandleMemberDestroyed(lifecycle.Id,snapshot.Time);
                if(_announcedDestroyedUnits.Add(lifecycle.Id))_log?.LogInfo("Observed unit loss: "+lifecycle.DisplayName);
            }
            _groundSupport.ResolveDestroyedThreats(snapshot.Time);
        }

        private void AnnounceCriticalAttack(Snapshot snapshot, RadioEvent evt, float now)
        {
            if (!_config.NewContactCalls.Value) return;
            if(ObserveNuclearLaunch(snapshot,evt,now))return;
            if(now < _nextCriticalThreatAt && !evt.SubjectIsMissile)return;
            AirbaseInfo? threatenedBase = CriticalThreatPolicy.TargetBase(snapshot,evt);
            if (!threatenedBase.HasValue) return;
            float last;
            if (_criticalThreatTimes.TryGetValue(evt.AttackerId, out last) && now-last < (evt.SubjectIsMissile?10f:60f)) return;
            string report = CriticalThreatPolicy.Text(_config.AwacsCallsign.Value,threatenedBase?.Name,evt.SubjectIsMissile);
            string launchAircraft=CriticalThreatPolicy.LaunchAircraft(snapshot,evt);if(launchAircraft!=null){string sourceTrack=CriticalThreatPolicy.LaunchTrack(snapshot,evt);report+=" Launch source, an enemy "+launchAircraft+(sourceTrack==null?".":", "+sourceTrack.ToLowerInvariant()+".");}
            if(launchAircraft==null)report+=" Launch source unconfirmed.";
            _log.LogInfo("Missile warning source: attacker="+evt.AttackerId+"; identified="+(launchAircraft??"unconfirmed")+"; target="+threatenedBase.Value.Name);
            if(_config.RecordedCasBriefings.Value&&RecordedControllerReports.Critical(snapshot,evt,_config.EffectivePlayerCallsign,_config.AwacsCallsign.Value,out var recordedCritical))report=recordedCritical;
            if (QueueText(RadioRole.Awacs, RadioEventType.CriticalThreat, report, now, 75, 7f, 0f, false, bypassStartupHold: true))
            {
                _criticalThreatTimes[evt.AttackerId] = now;
                _nextCriticalThreatAt = now + 25f;
            }
        }

        private void DetectContacts(Snapshot snapshot)
        {
            bool enabled=_config.NewContactCalls.Value&&!_config.CriticalContactsOnly.Value&&!_routineAwacsQuiet&&!SuppressAutomaticAirContacts();
            if(!enabled)return;
            foreach(var item in snapshot.Contacts.Where(c=>c.Observed&&c.IsAircraft&&c.Id!=0))
            {
                if(!_announcedContacts.Add(item.Id))continue;
                QueueContact(snapshot,item,RadioEventType.NewContact,"awacs_new_contact",50,5,5);
                _suppressPictureUntil=System.Math.Max(_suppressPictureUntil,snapshot.Time+PictureSuppressAfterContactSeconds);
            }
        }

        private void DetectMissiles(Snapshot snapshot)
        {
            if(_config.MissileWarnings.Value||_config.PlayerDefensiveCalls.Value)
                foreach(var missile in snapshot.MissileThreats.Where(m=>m.Id!=0))
                    if(_warnedMissiles.Add(missile.Id))AnnounceMissileThreat(snapshot,missile.BearingFromPlayerDeg,snapshot.Time);
        }

        /// <summary>Announces a fresh missile threat with top priority. A live missile trumps
        /// routine chatter, so whatever AWACS/tower call is mid-transmission is cut off and the
        /// pending queue is purged (the calls below are urgent) before the warning goes out.
        /// Closely-spaced launches queue behind one another instead of stomping the last warning.</summary>
        private void AnnounceMissileThreat(Snapshot snapshot,float missileBearingDeg,float now)
        {
            if(!_config.RadioMissileAlerts.Value)return;
            bool interrupt=now>_lastMissileWarnAt+MissileInterruptDebounceSeconds;
            _lastMissileWarnAt=now;
            if(interrupt)_output.StopAll();
            float quietUntil=now+MissileRoutineSuppressSeconds;
            _suppressPictureUntil=System.Math.Max(quietUntil,_suppressPictureUntil);
            _suppressRoutineAwacsUntil=System.Math.Max(quietUntil,_suppressRoutineAwacsUntil);
            string maneuver=EscapeBreakCall(missileBearingDeg,snapshot.Player.HeadingDeg);
            var details=Slots("callsign",_config.EffectivePlayerCallsign,"bearing",NumberSpeech.Bearing(missileBearingDeg),"break",maneuver);
            if(_config.MissileWarnings.Value)Queue(RadioRole.Awacs,RadioEventType.MissileThreat,"awacs_missile",details,now,100,3,0,true);
            if(_config.PlayerDefensiveCalls.Value)QueueText(RadioRole.Player,RadioEventType.PlayerDefensiveCall,"missile, "+maneuver+"!",now,100,2.5f,0,true,PlayerDefensiveDuplicateSeconds);
        }

        /// <summary>The defensive break to escape an incoming missile: turn to drive the threat onto
        /// the 3/9 line (the beam) with the smaller turn. A threat ahead of the wingline is beamed by
        /// breaking away from it; a threat behind the wingline by breaking toward its side.</summary>
        private static string EscapeBreakCall(float missileBearingDeg,float playerHeadingDeg)
        {
            double side=((missileBearingDeg-playerHeadingDeg)%360+360)%360;
            return side>90&&side<=180||side>270 ? "break right" : "break left";
        }

        private void DetectEjection(Snapshot snapshot)
        {
            if(!snapshot.Player.Ejected||_ejectionAnnounced)return;
            _ejectionAnnounced=true;
            ResetMissionRoleToGeneral("ejection",snapshot.Time,false);
            bool emergency=_config.PlayerEjectionCalls.Value&&!IsNormalAirportExitEjection(snapshot);
            if(emergency){_queue.Clear();_output.TransmitImmediate(RadioRole.Player,RadioEventType.PlayerEjectionCall,"mayday! mayday! ejecting!",3);}
        }

        private bool IsNormalAirportExitEjection(Snapshot snapshot)
{
    if (_successfulAirportLanding) return true;
    var pilot = snapshot.Player;
    if (pilot.Destroyed || !pilot.Grounded) return false;
    return TryGetHomeBase(snapshot, out var field, out float distance) && IsNearAirbase(field, distance);
}

        private bool DetectPlayerDestroyed(Snapshot snapshot)
        {
            if (!snapshot.Player.Destroyed || snapshot.Player.Ejected)
                return false;

            ResetMissionRoleToGeneral("aircraft destroyed", snapshot.Time, false);

            if (!_destroyedAudioStopped)
                StopAudioForPlayerDestroyed(snapshot);

            return true;
        }

        private void ObserveUncrewedGroundEvents(Snapshot snapshot)
        {
            _patchedEvents.Clear();RadioEventBus.Drain(_patchedEvents);
            foreach(var evt in _patchedEvents)
            {
                if(evt.Type==RadioEventType.FriendlyFireEvidence&&MultiplayerRadio.Host){ObserveFriendlyFire(evt,snapshot);continue;}
                if(evt.Type==RadioEventType.UnitDestroyed)
                {_announcedDestroyedUnits.Add(evt.SubjectId);_groundSupport.HandleAttackerDestroyed(evt.SubjectId);_groundSupport.HandleMemberDestroyed(evt.SubjectId,snapshot.Time);}
                else if(evt.Type==RadioEventType.GroundUnitUnderAttack){if(MultiplayerRadio.Host)_groundSupport.HandleGroundUnitUnderAttack(snapshot,evt,snapshot.Time);else _groundSupport.ObserveUncrewedAttack(evt,snapshot.Time);}
                else if(MultiplayerRadio.Host&&evt.Type==RadioEventType.CommandAuthorization||MultiplayerRadio.Host&&evt.Type==RadioEventType.CommandMission)HandleCommandAnnouncement(snapshot,evt);
                else if(MultiplayerRadio.Host&&evt.Type==RadioEventType.FriendlyPilotEvent){if(!TryEasterEggEvent(snapshot,evt))QueuePilotEvent(snapshot,evt);}
                else if(MultiplayerRadio.Host&&evt.Type==RadioEventType.FriendlyPilotRtb){if(!TryEasterEggEvent(snapshot,evt))QueuePilotRtb(snapshot,evt);}
                else if(MultiplayerRadio.Host&&evt.Type==RadioEventType.FriendlyWeaponCall){if(!TryEasterEggEvent(snapshot,evt)){string call=RadioText.FormatPlayerWeaponCall(evt.Text);if(!string.IsNullOrEmpty(call))_chatter.AddCandidate(evt.SubjectId,evt.SubjectName,"battlefield_weapon",Slots("call",call),snapshot.Time,2);}}
                else if(MultiplayerRadio.Host&&evt.Type==RadioEventType.FriendlyDefensiveCall){if(!TryEasterEggEvent(snapshot,evt))_chatter.AddCandidate(evt.SubjectId,evt.SubjectName,"battlefield_defensive",Slots("missile_confirmed","true"),snapshot.Time,3);}
                else if(evt.Type==RadioEventType.PlayerKill)_groundSupport.HandlePlayerKill(evt.SubjectId);
                else if(evt.Type==RadioEventType.CriticalThreat&&_config.NewContactCalls.Value){var target=CriticalThreatPolicy.TargetBase(snapshot,evt);if(target.HasValue)_nuclearSalvo.Observe(evt,target.Value.Name,snapshot.Time);}
            }
            _groundSupport.ObserveWhileUncrewed(snapshot);
            if(MultiplayerRadio.Host)UpdateFriendlyFire(snapshot);
            UpdateNaval(snapshot);
            var recognitionTargets=new List<string>();_groundSupport.AddRecognitionTargets(recognitionTargets);
            if(_naval!=null)foreach(var ship in _naval.Ships)if(recognitionTargets.Count<24&&!ship.Closed&&!ship.Resolved&&(ship.Pending||ship.Accepted)&&!recognitionTargets.Contains(ship.Callsign))recognitionTargets.Add(ship.Callsign);
            RadioSpeechContext.Set(snapshot,recognitionTargets);
        }
        private void StopAudioForPlayerDestroyed(Snapshot snapshot=null)
        {
            if (_destroyedAudioStopped)
                return;

            _destroyedAudioStopped = true;
            _queue.Clear();
            // Losing the controlled-aircraft reference (menu/seat change) is not
            // evidence of a death, and a destroyed aircraft does not prove no chute.
            if(snapshot==null||!snapshot.Player.Destroyed&&!snapshot.Player.Ejected){_output.StopAll();return;}
            string key=snapshot.Player.Ejected?"player_aircraft_destroyed_ejection":"player_aircraft_destroyed_unknown";
            if(!RecordedRadioLibrary.Current.TryPick("overlord",key,null,out var line)){_output.StopAll();return;}
            string text=line.Text;
            _output.TransmitImmediate(RadioRole.Awacs, RadioEventType.PlayerAircraftDestroyed, text, 4f);
            _log.LogInfo($"[Awacs] {text}");
        }

        private bool IsStartupTakeoffCandidate(Snapshot snapshot)
        {
            bool live=snapshot!=null&&snapshot.InMission&&snapshot.Player.Valid;
            if(!live||_takeoffClearanceAnnounced||!_config.TakeoffCalls.Value)return false;
            var pilot=snapshot.Player;
            bool departing=pilot.Grounded||(pilot.GearDown&&pilot.AltitudeAglM<30&&pilot.SpeedMs<150)||(pilot.AltitudeAglM<8&&pilot.SpeedMs<80);
            return departing&&TryGetHomeBase(snapshot,out var field,out float range)&&IsNearAirbase(field,range);
        }

        private bool HasAnyRadioAudioWork() => System.Enum.GetValues(typeof(RadioRole)).Cast<RadioRole>().Any(_output.HasAudioWork);

        private bool HasQueuedTransmission(RadioEventType type)
        {
            for (int i = 0; i < _queue.Count; i++)
            {
                if (_queue[i].Type == type)
                    return true;
            }

            return false;
        }

        private bool HasQueuedTransmission(RadioRole role)
        {
            for (int i = 0; i < _queue.Count; i++)
            {
                if (_queue[i].Role == role)
                    return true;
            }

            return false;
        }

        private void ReleasePendingGroundSupportHails(float now)
        {
            if (_stableGrounded != false)
                return;

            _groundSupport.ReleasePendingHails(now);
        }

        /// <summary>With voice commands on and RequestDriven set, clearances and AWACS info are
        /// pull, not push: no automatic takeoff/approach/landing clearances and no periodic
        /// picture/vector/RTB-advisory calls — the player keys up and asks. Event-driven calls
        /// stay automatic: new contacts, missile warnings, splashes, bingo fuel, the airborne
        /// handoff, and welcome-home. The startup radio gate still holds AWACS while the player
        /// sits on the ramp (up to the usual 90 s cap).</summary>
        private bool RequestDrivenComms()
        {
            return _config.RadioCommandsAvailable && _config.VoiceRequestDriven.Value;
        }

        private bool SpokenTowerReadbacksEnabled()
        {
            return _config.RadioCommandsAvailable && _config.VoiceRequireTowerReadbacks.Value;
        }

        private void AnnounceAutomaticDeparture(Snapshot world, AirbaseInfo field)
        {
            var words = TowerSlots(field);
            string eventKey = CarrierCommsPolicy.TakeoffPhraseKey(field.IsCarrier);
            _takeoffClearanceAnnounced = true;
            _startupGate.OnAutomaticTakeoffClearance(world.Time);
            Queue(RadioRole.Tower, RadioEventType.TowerTakeoff, eventKey, words, world.Time, 70, 4, 0, false);
        }

        private void DetectTower(Snapshot snapshot)
        {
            bool homeKnown=TryGetHomeBase(snapshot,out var home,out float range);
            bool near=homeKnown&&IsNearAirbase(home,range);
            bool procedural=UseProceduralTower(snapshot);
            bool onGround=snapshot.Player.Grounded;
            _groundedTicks=onGround?_groundedTicks+1:0;
            _airborneTicks=onGround?0:_airborneTicks+1;
            bool settled=(onGround?_groundedTicks:_airborneTicks)>=StableTicksRequired;
            if(!settled||_stableGrounded==onGround)return;
            bool? previous=_stableGrounded;_stableGrounded=onGround;
            if(onGround)
            {
                if(previous==false)
                {
                    _airborneAnnounced=false;_awaitingAwacsCheckIn=false;_checkInReminderDue=float.PositiveInfinity;
                    ResetMissionRoleToGeneral("landing",snapshot.Time,true);
                    if(!procedural&&near&&_config.LandingCalls.Value&&!_landedAnnounced)
                    {
                        _landedAnnounced=true;
                        Queue(RadioRole.Tower,RadioEventType.TowerLanded,CarrierCommsPolicy.LandedPhraseKey(home.IsCarrier),CommonSlots(),snapshot.Time,70,4,0,false);
                    }
                }
                else if(!procedural&&near&&_config.TakeoffCalls.Value&&!_takeoffClearanceAnnounced&&!RequestDrivenComms())
                {
                    AnnounceAutomaticDeparture(snapshot, home);
                }
                return;
            }
            _successfulAirportLanding=false;ReleasePendingGroundSupportHails(snapshot.Time);
            if(previous!=true)return;
            _checkedInThisSortie=false;ResetMissionRoleToGeneral("takeoff",snapshot.Time,true);
            if(_config.TakeoffCalls.Value&&_config.RadioCommandsAvailable&&(near||TowerDepartureContext.AtFriendlyDepartureSite(snapshot)))_checkInReminderDue=snapshot.Time+8;
            if(!near||!_config.TakeoffCalls.Value||_airborneAnnounced)return;
            if(!procedural)
            {
                Queue(RadioRole.Tower,RadioEventType.TowerAirborne,CarrierCommsPolicy.AirbornePhraseKey(home.IsCarrier),CommonSlots(),snapshot.Time,70,4,0,false);
                _airborneAnnounced=true;_awaitingAwacsCheckIn=_config.RadioCommandsAvailable;
                return;
            }
            int aircraft=snapshot.Player.AircraftInstanceId;
            bool deckDeparture=_deckPad.AircraftId==aircraft&&!_deckPad.Arrival&&_deckPad.Stage=="depart";
            bool runwayDeparture=_towerProcedure.AircraftId==aircraft&&!_towerProcedure.Arrival&&_towerProcedure.Stage==TowerProcedureStage.DepartureCleared;
            if(!deckDeparture&&!runwayDeparture)
            {
                QueueUntrackedDepartureHandoff(snapshot,home);
                _airborneAnnounced=true;_awaitingAwacsCheckIn=_config.RadioCommandsAvailable;
            }
        }

        private void DetectApproach(Snapshot snapshot)
        {
            if(!_config.ApproachCalls.Value||snapshot.Player.Grounded)return;
            bool procedural=UseProceduralTower(snapshot);
            AirbaseInfo field;float distance;
            if(procedural)
            {
                if(!TryProcedureBase(snapshot,true,out field))return;
                distance=GPos.Distance2D(field.Position,snapshot.Player.Position);
            }
            else if(!TryGetHomeBase(snapshot,out field,out distance))return;
            bool closing=_approachInbound.UpdateClosing(distance,ApproachMinClosingMeters);
            if(distance>ApproachResetDistanceM)
            {
                _approachAnnounced=_finalAnnounced=false;_approachInbound.ResetInbound();return;
            }
            var pilot=snapshot.Player;
            bool configured=pilot.AltitudeAglM<ApproachMaxAltitudeAglM&&(pilot.Velocity.y< -1.5f||pilot.GearDown||distance<ApproachCloseRangeM||IsPointedAt(pilot.Position,pilot.HeadingDeg,field.Position,ApproachHeadingToleranceDeg));
            _approachInbound.Track(configured&&closing,snapshot.Time,ApproachInboundGraceSeconds);
            bool announce=!RequestDrivenComms()&&!_approachAnnounced&&distance<ApproachCallDistanceM&&_approachInbound.InboundFor(snapshot.Time,ApproachRequiredInboundSeconds);
            if(!announce)return;
            string pilotName=_config.EffectivePlayerCallsign;
            if(HandleApproachRequest(snapshot,"Approach, "+pilotName+", inbound.",new VoiceIntent{Kind=VoiceIntentKind.RequestApproach,Station=VoiceStation.Tower},pilotName))return;
            _approachAnnounced=true;
            if(procedural)RespondProcedure(snapshot,pilotName,true);
            else Queue(RadioRole.Tower,RadioEventType.TowerApproach,CarrierCommsPolicy.ApproachPhraseKey(field.IsCarrier),CommonSlots(),snapshot.Time,70,4,20,false);
        }

        /// <summary>Quiet automatic combat information only from an explicit player command.
        /// Weapon state and flight direction are deliberately not treated as intent.
        /// This never gates urgent calls or direct voice-command responses.</summary>
        private void UpdateRoutineAwacsQuietState(Snapshot snapshot)
{
    bool muted = _awacsTrafficMode != AwacsTrafficMode.Normal;
    if (_routineAwacsQuiet == muted) return;
    _routineAwacsQuiet = muted;
    if (muted)
    {
        DropUnrequestedContactTraffic();
        if (_awacsTrafficMode == AwacsTrafficMode.Winchester) _groundSupport.StopHails();
        _rtbInbound.Reset();
    }
    else ReleasePendingGroundSupportHails(snapshot.Time);
    _log?.LogInfo("Routine controller traffic mode: " + _awacsTrafficMode);
}
private void DropUnrequestedContactTraffic()
{
    _startupGate.RemoveHeldAwacs(item => IsContactInfoCall(item.Type));
    _queue.RemoveAll(item => !item.BypassStartupHold && IsContactInfoCall(item.Type));
    _output.StopTransmissions(RadioEventType.NewContact);
}

        private void DetectRtb(Snapshot snapshot)
        {
            var pilot=snapshot.Player;
            if(!_config.RtbCalls.Value||pilot.Ejected||pilot.Grounded||!TryGetHomeBase(snapshot,out var home,out float range))return;
            var details=Slots("callsign",_config.EffectivePlayerCallsign,"awacs",_config.AwacsCallsign.Value,"bearing",NumberSpeech.Bearing(GPos.Bearing(pilot.Position,home.Position)),"range",RadioText.FormatRange(range,snapshot.Units));
            bool bingo=pilot.FuelFraction>0&&pilot.FuelFraction<=RtbFuelBingoFraction;
            if(bingo&&!_rtbFuelAnnounced){_rtbFuelAnnounced=true;Queue(RadioRole.Awacs,RadioEventType.RtbFuel,"awacs_rtb_fuel",details,snapshot.Time,55,4,300,false);}
            if(_routineAwacsQuiet||RequestDrivenComms())return;
            if(range<RtbVectorMinDistanceM||range>RtbVectorMaxDistanceM){_rtbInbound.Reset();return;}
            bool headingHome=IsPointedAt(pilot.Position,pilot.HeadingDeg,home.Position,RtbVectorHeadingToleranceDeg);
            bool closing=_rtbInbound.UpdateClosing(range,RtbVectorMinClosingMeters);
            _rtbInbound.Track(headingHome&&closing&&pilot.SpeedMs>60,snapshot.Time,RtbVectorInboundGraceSeconds);
            if(_rtbInbound.InboundFor(snapshot.Time,RtbVectorRequiredInboundSeconds))Queue(RadioRole.Awacs,RadioEventType.RtbVector,"awacs_rtb_vector",details,snapshot.Time,35,4,RtbVectorCooldownSeconds,false);
        }

        private void DetectVector(Snapshot snapshot)
        {
            bool permitted=_config.VectorToTargetCalls.Value&&!RequestDrivenComms()&&!_routineAwacsQuiet&&snapshot.Time>=_suppressRoutineAwacsUntil;
            if(permitted&&snapshot.HasSelectedTarget&&GPos.Distance2D(snapshot.SelectedTarget.Position,snapshot.Player.Position)>VectorSuppressDistanceM)
                QueueContact(snapshot,snapshot.SelectedTarget,RadioEventType.VectorToTarget,"awacs_vector",40,5,_config.VectorIntervalSeconds.Value);
        }

        private void DetectPicture(Snapshot snapshot)
        {
            bool permitted=_config.PictureUpdateCalls.Value&&!RequestDrivenComms()&&!_routineAwacsQuiet&&snapshot.Time>=System.Math.Max(_suppressPictureUntil,_suppressRoutineAwacsUntil);
            uint excluded=snapshot.HasSelectedTarget&&_config.VectorToTargetCalls.Value?snapshot.SelectedTarget.Id:0;
            if(permitted&&TryNearestContact(snapshot,excluded,out var candidate))QueueContact(snapshot,candidate,RadioEventType.PictureUpdate,"awacs_picture",30,5,_config.PictureIntervalSeconds.Value);
        }

        private void HandleVoiceCommand(Snapshot snapshot, string transcript, float now, bool interpreted=false, RadioNet sourceNet=RadioNet.Auto,string commandSource=null)
        {
            string text = transcript == null ? string.Empty : transcript.Trim();
            if (!SpeechTranscriptFilter.HasWords(text))
                return;

            if(HandlePlayerClearance(snapshot,text,sourceNet))return;
            text=RadioConversation.RepairWording(text);var recoveryTargets=new List<string>();_groundSupport.AddRecognitionTargets(recoveryTargets);
            if(_naval!=null)foreach(var ship in _naval.Ships)if(!ship.Closed&&!ship.Resolved&&(ship.Pending||ship.Accepted))recoveryTargets.Add(ship.Callsign);
            text=RadioTranscriptRecovery.Correct(text,_config.EffectivePlayerCallsign,recoveryTargets,out string recoveryReason);
            if(recoveryReason!=null)_log.LogInfo("Voice wording repaired.");
            VoiceIntent intent = VoiceIntentParser.Parse(text, _config.AwacsCallsign.Value, _config.EffectivePlayerCallsign);
            var transmitNet=sourceNet!=RadioNet.Auto?sourceNet:RadioNetPanel.Active?RadioNetPanel.LastTransmit:RadioNet.Command;
            // A named friendly/human recipient is not an invitation for a controller to answer.
            if(intent.Station==VoiceStation.Unspecified&&!RadioConversation.StartsWithCallsign(text,_config.EffectivePlayerCallsign)){
                foreach(var unit in snapshot.UnitLifecycles){if(!unit.IsFriendly||unit.IsPlayer)continue;string recipient=FriendlyTacticalRegistry.Current.UnitCallsign(unit.Id);
                    if(!string.IsNullOrEmpty(recipient)&&RadioConversation.StartsWithCallsign(text,recipient)&&!recoveryTargets.Contains(recipient)&&!VoiceIntentParser.IsGroundAddress(text)){
                        _radioConversation.Clear();_log.LogInfo("Radio recipient is another unit: "+recipient+"; controller remains silent.");return;
                    }}
            }
            _radioConversation.Resolve(ref intent,text,_config.EffectivePlayerCallsign,snapshot.Player.AircraftInstanceId,transmitNet,now);
            if(!SpokenTowerReadbacksEnabled()){
                var acknowledgement=_towerAcknowledgement.Match(text,snapshot.Player.AircraftInstanceId,_config.EffectivePlayerCallsign,transmitNet,now);
                if(acknowledgement!=TowerAcknowledgementResult.None){
                    if(acknowledgement==TowerAcknowledgementResult.WrongRunway)QueueVoiceResponse(RadioRole.Tower,RadioEventType.VoiceCommandResponse,"tower_readback_incorrect",VoiceSlots(_config.EffectivePlayerCallsign),now);
                    _log.LogInfo("Optional Tower readback: "+acknowledgement+"; no new clearance requested.");return;
                }
            }
            if(TryPlayerDialogue(snapshot,text,intent,transmitNet,now))return;
            if(PlayerDialoguePolicy.Courtesy(text,_config.EffectivePlayerCallsign)){
                _log.LogInfo("Radio acknowledgement received; no controller clarification required.");return;
            }
            if(intent.Station==VoiceStation.Tower&&RadioConversation.Emergency(text))intent.Kind=VoiceIntentKind.DeclareEmergencyArrival;
            if(intent.Station==VoiceStation.Awacs&&RadioConversation.Emergency(text)){
                RespondPlayerMayday(snapshot,text);return;
            }
            text=RadioConversation.IdentifyAssist(text,_config.EffectivePlayerCallsign);
            if(_towerReplyContext.TryResolve(ref intent,text,snapshot.Player.AircraftInstanceId,now))
                _log.LogInfo("Tower readiness follow-up matched the active approach exchange.");
            bool casualConversation=intent.Kind==VoiceIntentKind.Unknown&&intent.StationAddressed&&intent.Station==VoiceStation.Awacs&&RadioConversation.Casual(text);
            if(casualConversation){intent.Callsign=_config.EffectivePlayerCallsign;intent.CallsignSpoken=VoiceIntentParser.ContainsSpokenCallsign(text,_config.EffectivePlayerCallsign);}
            if(MultiplayerRadio.InterceptCommand(text,_config.EffectivePlayerCallsign))return;
            RadioNetPanel.Addressed(intent.Station);
            string callsign = string.IsNullOrEmpty(intent.Callsign) ? _config.EffectivePlayerCallsign : intent.Callsign;
            _log.LogInfo($"Voice command: {intent.Kind} ({intent.Station}); route={commandSource??(interpreted?"validated-command":"direct-parser")}");

            if (text.Length > 0 && _config.VoiceShowRecognizedText.Value)
                _output.ShowSubtitle(RadioRole.Player, text, 4f);

            if(intent.Station==VoiceStation.Awacs&&System.Text.RegularExpressions.Regex.IsMatch(SpeechText.Normalize(text),@"\b(status|situation)\b")){
                bool friendly=false;foreach(var unit in snapshot.UnitLifecycles)if(unit.IsFriendly&&!unit.IsPlayer){string name=FriendlyTacticalRegistry.Current.UnitCallsign(unit.Id);if(!string.IsNullOrEmpty(name)&&VoiceIntentParser.ContainsSpokenCallsign(text,name))friendly=true;}
                if(friendly){QueueRecordedController("awacs_friendly_status_unavailable","awacs_unable",now);return;}
            }
            if(intent.Station==VoiceStation.Awacs&&System.Text.RegularExpressions.Regex.IsMatch(SpeechText.Normalize(text),@"\b(weather|forecast|visibility|wind)\b")){
                QueueRecordedController("awacs_weather_unavailable","awacs_unable",now);return;
            }
            if (intent.Station == VoiceStation.Awacs && _config.StrikeOpportunities.Value && _operations.TryReply(snapshot, text, callsign, _config.AwacsCallsign.Value, out string opportunityReply))
            {
                QueueText(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, opportunityReply, now, VoiceResponsePriority, 7f, 0f, false, bypassStartupHold: true);
                return;
            }
            bool namedTrack = commandSource=="deterministic-speech" && intent.Kind==VoiceIntentKind.RequestVector &&
                DeterministicRadio.NamesTrack(text);
            if (commandSource == "deterministic-speech" && intent.Kind == VoiceIntentKind.RequestVector &&
                SpeechText.IndexOfWord(SpeechText.Normalize(text), "vector to my selected contact") >= 0)
            {
                if (SelectedContactUnchanged(snapshot, snapshot.SelectedTarget.Id) && !IsKnownDestroyed(snapshot.SelectedTarget.Id))
                    QueueContact(snapshot, snapshot.SelectedTarget, RadioEventType.VectorToTarget, "awacs_vector", VoiceResponsePriority,
                        5f, 0f, force: true, callsignOverride: callsign);
                else QueueVoiceResponse(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, "awacs_no_target", VoiceSlots(callsign), now);
                return;
            }
            if(intent.Kind!=VoiceIntentKind.RequestAssignedAssistVector&&!namedTrack&&HandleNavalResupply(snapshot,text,intent))return;
            if(intent.Station!=VoiceStation.Tower&&_naval!=null&&_naval.Handle(text,_config.EffectivePlayerCallsign))return;
            
            // Ground traffic is addressed directly rather than through Tower/AWACS format.
            // Acceptances require both callsigns; a decline needs the ground callsign plus
            // unmistakable negative wording such as "unable".
            if ((intent.Station != VoiceStation.Tower || VoiceIntentParser.IsGroundSupportDecline(text)) &&
                _groundSupport.TryHandleTransmission(snapshot, text, now))
            {
                if(VoiceIntentParser.IsGroundSupportAcceptance(text)&&VoiceIntentParser.ContainsSpokenCallsign(text,_config.EffectivePlayerCallsign)){_naval?.ReleaseForSwitch();ResetMissionRoleToGeneral("named assist accepted",now,true);}
                CancelTransmissions(RadioEventType.VoiceCommandResponse);
                return;
            }

            if (SpokenTowerReadbacksEnabled() && _readbacks.TryHandle(text, intent, now))
                return;
            if (VoiceIntentParser.IsGroundAddress(text))
            { _log.LogInfo("Ground-addressed transmission left off AWACS channel."); return; }

            if (!ValidateRadioDiscipline(intent,text,callsign,casualConversation,now)) return;

            if (intent.Station == VoiceStation.Awacs && intent.CallsignSpoken)
            { _lastAwacsConversationAt = now; _conversationAircraft = snapshot.Player.AircraftInstanceId; }
            if(HandleApproachRequest(snapshot,text,intent,callsign))return;
            DispatchCommand(snapshot,intent,text,callsign,now,namedTrack,recoveryTargets.Count);
        }

        private void ApplyMissionTrafficPolicy(float now, bool previouslySuppressed)
        {
            bool holdsRequests = SuppressGroundSupportHails();
            if (previouslySuppressed && !holdsRequests) _groundSupport.ReleasePendingHails(now);
            if (holdsRequests) _groundSupport.StopHails();
            if (!SuppressAutomaticAirContacts()) return;
            CancelTransmissions(RadioEventType.NewContact);
            _startupGate.RemoveHeldAwacs(call => call.Type == RadioEventType.NewContact);
        }

        private void RespondMissionRoleCheckIn(
            Snapshot snapshot,
            FlightMissionRole role,
            float now,
            string callsign)
        {
            if(_naval!=null&&_naval.ActiveTask){((INavalCalloutSink)this).NavalUnable();return;}
            string taskReply = null;
            if (role != FlightMissionRole.None && MultiplayerRadio.Active)
            {
                var preview = new MissionTaskCoordinator();
                if (preview.TryAssign(snapshot, role, callsign, _config.AwacsCallsign.Value, out _, _mapTaskTarget, _mapTaskTargets) &&
                    MultiplayerRadio.InterceptMission(snapshot, role, preview.TargetIds.ToArray(), _joiningMission)) return;
            }
            if (role != FlightMissionRole.None && !_missionTask.TryAssign(snapshot, role, callsign,
                _config.AwacsCallsign.Value, out taskReply, _mapTaskTarget, _mapTaskTargets))
            {
                QueueVoiceResponse(RadioRole.Awacs, RadioEventType.VoiceCommandResponse,
                    role == FlightMissionRole.Sead ? "awacs_mission_sead_clean" : "awacs_no_target", VoiceSlots(callsign), now);
                _output.ShowSubtitle(RadioRole.System, _missionTask.FailureReason + " Previous task retained.", 8f);
                return;
            }
            _missionTaskGivenAt = now;
            _groundSupport.ReleaseForTaskSwitch(now);
            _groundSupport.CancelCounterBattery(now,false);
            bool groundWasSuppressed = SuppressGroundSupportHails();
            _flightMissionRole = role;
            CompleteControllerCheckIn();

            ApplyMissionTrafficPolicy(now, groundWasSuppressed);

            _resupplyTask.Clear();
            _operations.ClearTask();
            ClearMissionCas();
            if (role != FlightMissionRole.None)
            {
                TacticalTaskVisual.Set(true, _missionTask.Position, _missionTask.Label, 1000);
                if(!BeginMissionCas(snapshot))QueueText(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, taskReply, now, VoiceResponsePriority, 8f, 0f, false,duplicateWindowSeconds:0,bypassStartupHold:true);
            }
            else
            {
                _missionTask.Clear();
                TacticalTaskVisual.Clear();
                if(role==FlightMissionRole.None)QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,"awacs_mission_general",CheckInSlots(snapshot,callsign),now);
                else {
                    QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,role==FlightMissionRole.Sead?"awacs_mission_sead_clean":"awacs_no_target",VoiceSlots(callsign),now);
                    _output.ShowSubtitle(RadioRole.Awacs,_missionTask.FailureReason,8f);
                }
            }

            _log.LogInfo($"Flight mission role set to {role}; ground hails suppressed={SuppressGroundSupportHails()}, new-contact calls suppressed={SuppressAutomaticAirContacts()}.");
        }

        private void ResetMissionRoleToGeneral(string reason, float now, bool releaseGroundHails)
{
    var previous = _flightMissionRole;
    bool wake = previous != FlightMissionRole.None && releaseGroundHails && SuppressGroundSupportHails();
    ClearCombatTaskSelection(); _resupplyTask.Clear(); _operations.ClearTask();
    _flightMissionRole = FlightMissionRole.None;
    if (wake) _groundSupport.ReleasePendingHails(now);
    if (previous != FlightMissionRole.None) _log?.LogInfo("Mission role ended: " + previous + "; reason=" + reason);
}
private void ClearCombatTaskSelection() { ClearMissionCas(); _missionTask.Clear(); TacticalTaskVisual.Clear(); }

        private bool SuppressGroundSupportHails()
        {
            return FlightMissionRolePolicy.SuppressGroundSupportHails(_flightMissionRole) ||
                   _awacsTrafficMode == AwacsTrafficMode.Winchester;
        }

        private bool SuppressAutomaticAirContacts()
        {
            return FlightMissionRolePolicy.SuppressAutomaticAirContacts(_flightMissionRole);
        }

        private static string MissionRoleSpeech(FlightMissionRole role)
{
    var names = new Dictionary<FlightMissionRole, string> {
        [FlightMissionRole.Cas] = "close air support", [FlightMissionRole.Cap] = "combat air patrol",
        [FlightMissionRole.SearchAndDestroy] = "search and destroy", [FlightMissionRole.Strike] = "strike",
        [FlightMissionRole.MaritimeStrike] = "maritime strike, anti-surface warfare"
    };
    return names.TryGetValue(role, out string words) ? words : "general mission";
}

        private static bool TryNearestRadarEmitter(Snapshot snapshot, out RadarEmitterInfo nearest)
{
    int selected = -1;
    double best = double.PositiveInfinity;
    var origin = snapshot.Player.Position;
    for (int i = snapshot.RadarEmitters.Count; i > 0;)
    {
        var target = snapshot.RadarEmitters[--i].Position;
        double x = (double)target.x - origin.x, z = (double)target.z - origin.z;
        double squared = x * x + z * z;
        // Reverse traversal plus equality preserves the earliest equally near emitter.
        if (double.IsNaN(squared) || double.IsInfinity(squared) || squared > best) continue;
        best = squared; selected = i;
    }
    nearest = selected < 0 ? default(RadarEmitterInfo) : snapshot.RadarEmitters[selected];
    return selected >= 0;
}

        private void SetAwacsTrafficMode(AwacsTrafficMode mode, float now, string callsign)
{
    string phrase;
    switch (mode)
    {
        case AwacsTrafficMode.Normal: phrase = "awacs_radio_resumed"; break;
        case AwacsTrafficMode.Quiet: phrase = "awacs_radio_quiet"; break;
        default: phrase = "awacs_winchester"; break;
    }
    _awacsTrafficMode = mode;
    if (SuppressGroundSupportHails()) _groundSupport.StopHails(); else ReleasePendingGroundSupportHails(now);
    QueueVoiceResponse(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, phrase, VoiceSlots(callsign), now);
}

        private IDictionary<string,string> CheckInSlots(Snapshot snapshot,string callsign)
        {
            var slots=VoiceSlots(callsign);
            slots["recorded_phase"]=!snapshot.Player.Valid||snapshot.Player.Destroyed||snapshot.Player.Ejected?"limited":snapshot.Player.Grounded?"ground":_resupplyTask.Active||_groundSupport.HasActiveTask||_missionTask.Active||(_naval!=null&&_naval.ActiveTask)?"tasked":_awacsTrafficMode==AwacsTrafficMode.Winchester?"limited":"airborne";
            return slots;
        }

        private void RespondAwacsCheckIn(Snapshot snapshot, float now, string callsign)
        {
            if (_flightMissionRole != FlightMissionRole.None && !_missionTask.Active && !_groundSupport.HasActiveTask && (_naval==null||!_naval.ActiveTask))
            {
                RespondMissionRoleCheckIn(snapshot, _flightMissionRole, now, callsign);
                return;
            }

            _checkedInThisSortie = true;
            _awaitingAwacsCheckIn = false;
            _checkInReminderDue = float.PositiveInfinity;
            _output.ClearAwacsCheckInPrompt();
            QueueVoiceResponse(RadioRole.Awacs, RadioEventType.VoiceCommandResponse,
                "awacs_check_in", CheckInSlots(snapshot,callsign), now);
            _log.LogInfo($"AWACS check-in complete for {callsign}.");
        }

        private void ClearTowerReadbackPrompts()
        {
            _output.ClearReadbackPrompt(TowerReadbackKind.Takeoff);
            _output.ClearReadbackPrompt(TowerReadbackKind.Landing);
            _output.ClearReadbackPrompt(TowerReadbackKind.Handoff);
            _output.ClearReadbackPrompt(TowerReadbackKind.LineUp);
        }

        private void PromptForMissingTowerReadbacks(float now)
        {
            if (!SpokenTowerReadbacksEnabled())
                return;

            bool towerBusy = HasQueuedTransmission(RadioRole.Tower) ||
                             _output.HasAudioWork(RadioRole.Tower);
            _readbacks.PromptForMissing(now, towerBusy || RadioRuntime.AwaitingTowerRecognition);
        }

        private void UpdateAwacsCheckInPrompt()
        {
            if(MultiplayerRadio.Active&&!PlayerRadioIdentity.Delivered||_localClearance.Needs(_sharedSnapshot)&&_sharedSnapshot.Player.Valid&&_sharedSnapshot.Player.Grounded){
                var world=_sharedSnapshot;
                if(world!=null&&world.Player.Valid&&TryGetHomeBase(world,out var home,out var distance)&&distance<35000&&_output is IClearancePromptOutput prompt)prompt.ShowClearancePrompt(TowerRadioNames.Spoken(PlayerClearanceRequest.Station(home)),world.Player.Grounded&&(home.IsCarrier||LocalDepartureController(world,out _)));
                else _output.ClearAwacsCheckInPrompt();
                return;
            }
            bool reminderDue = (_sharedSnapshot?.Time ?? _pilotNow) >= _checkInReminderDue;
            if (reminderDue && !_checkedInThisSortie && _sharedSnapshot != null && _sharedSnapshot.Player.Valid && !_sharedSnapshot.Player.Grounded)
                _awaitingAwacsCheckIn = true;
            if (!_awaitingAwacsCheckIn)
            {
                _output.ClearAwacsCheckInPrompt();
                return;
            }

            // Normally let Tower's handoff/readback finish first. After a confirmed
            // takeoff, unrelated Tower traffic cannot hide this visual reminder past its deadline.
            if (!reminderDue && (HasQueuedTransmission(RadioEventType.TowerAirborne) ||
                _output.HasAudioWork(RadioRole.Tower) ||
                _output.HasAudioWork(RadioRole.PlayerTower) ||
                _readbacks.Has(TowerReadbackKind.Handoff)))
            {
                return;
            }

            _output.ShowAwacsCheckInPrompt(_config.AwacsCallsign.Value, _config.EffectivePlayerCallsign);
        }

        private Dictionary<string, string> VoiceSlots(string callsign)
        {
            Dictionary<string, string> slots = CommonSlots();
            slots["callsign"] = callsign;
            return slots;
        }

        private void RespondTakeoff(Snapshot snapshot, float now, string callsign)
{
    if (RespondRemoteDeparture(snapshot, callsign)) return;
    if (PromptDepartureMode(snapshot)) return;
    if (UseProceduralTower(snapshot)) { RespondProcedure(snapshot, callsign, false); return; }
    string phrase = "tower_unable";
    RadioEventType kind = RadioEventType.VoiceCommandResponse;
    var fields = VoiceSlots(callsign);
    if (snapshot.Player.Grounded && TryGetHomeBase(snapshot, out var baseInfo, out float range) && IsNearAirbase(baseInfo, range))
    {
        fields = TowerSlots(baseInfo); fields["callsign"] = callsign;
        kind = RadioEventType.TowerTakeoff;
        phrase = CarrierCommsPolicy.TakeoffPhraseKey(baseInfo.IsCarrier);
        _startupGate.NoteTakeoffClearanceQueued(now); _takeoffClearanceAnnounced = true;
    }
    QueueVoiceResponse(RadioRole.Tower, kind, phrase, fields, now);
}

        private void RespondApproach(Snapshot snapshot, float now, string callsign)
        {
            if(UseProceduralTower(snapshot)){RespondProcedure(snapshot,callsign,true);return;}
            if(!snapshot.Player.Grounded&&TryGetHomeBase(snapshot,out AirbaseInfo home,out float distanceM))
            {
                _approachAnnounced=true;
                if(QueueVoiceResponse(RadioRole.Tower,RadioEventType.TowerApproach,
                    CarrierCommsPolicy.ApproachPhraseKey(home.IsCarrier),VoiceSlots(callsign),now)&&!home.IsCarrier)
                    _towerReplyContext.Expect(snapshot.Player.AircraftInstanceId,now,callsign);
            }
            else QueueVoiceResponse(RadioRole.Tower,RadioEventType.VoiceCommandResponse,"tower_unable",VoiceSlots(callsign),now);
        }

        private void RespondLanding(Snapshot snapshot,float now,string callsign)
        {
            if(UseProceduralTower(snapshot)){RespondProcedure(snapshot,callsign,true,true);return;}
            _towerReplyContext.Clear();_towerAcknowledgement.Clear();
            string key="tower_unable";var fields=VoiceSlots(callsign);var type=RadioEventType.VoiceCommandResponse;
            if(!snapshot.Player.Grounded&&TryGetHomeBase(snapshot,out var home,out float range))
            {
                if(range>=ApproachResetDistanceM){key=CarrierCommsPolicy.ContinueInboundPhraseKey(home.IsCarrier);fields["range"]=RadioText.FormatRange(range,snapshot.Units);}
                else
                {
                    _finalAnnounced=_approachAnnounced=true;
                    key=CarrierCommsPolicy.FinalPhraseKey(home.IsCarrier);type=RadioEventType.TowerFinal;
                    fields=TowerSlots(home);fields["callsign"]=callsign;
                }
            }
            QueueVoiceResponse(RadioRole.Tower,type,key,fields,now);
        }

        private void RespondPicture(Snapshot snapshot, float now, string callsign)
        {
            if (TryNearestContact(snapshot, 0, out ContactInfo contact))
                QueueContact(snapshot, contact, RadioEventType.RequestedPicture, "awacs_picture", VoiceResponsePriority, 5f, 0f, force: true, callsignOverride: callsign);
            else
                QueueVoiceResponse(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, "awacs_picture_clean", VoiceSlots(callsign), now);
        }

        private void RespondVector(Snapshot snapshot,float now,string callsign)
        {
            if(_groundSupport.CounterBatteryActive&&_groundSupport.TryCasBrief(snapshot))return;
            if(_missionTask.Active)
            {
                if(_config.CasBriefings.Value){if(_missionCas.HasSession)QueueMissionCas(snapshot,true);else BeginMissionCas(snapshot);}
                else QueueText(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,_missionTask.Vector(snapshot,callsign,_config.AwacsCallsign.Value),now,VoiceResponsePriority,7,0,false);
                return;
            }
            ContactInfo target=snapshot.SelectedTarget;
            bool found=snapshot.HasSelectedTarget||TryNearestContact(snapshot,0,out target);
            if(found)QueueContact(snapshot,target,RadioEventType.VectorToTarget,"awacs_vector",VoiceResponsePriority,5,0,true,callsign);
            else QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,"awacs_no_target",VoiceSlots(callsign),now);
        }

        private void RespondVectorObjective(Snapshot snapshot,float now,string callsign,string query)
        {
            var fields=VoiceSlots(callsign);
            string phrase="awacs_no_objective";
            if(snapshot.Objectives.Count>0)
            {
                bool hasQuery=!string.IsNullOrWhiteSpace(query);
                var candidates=snapshot.Objectives.Select(o=>new {Item=o,Score=VoiceIntentParser.LooseNameMatch(query,o.Name,out int score)?score:0}).Where(o=>hasQuery?o.Score>0:o.Item.HasPosition).OrderByDescending(o=>o.Score).ThenBy(o=>o.Item.DistanceM).Take(1).ToArray();
                phrase=hasQuery?"awacs_objective_unknown":"awacs_unable";
                if(candidates.Length>0)
                {
                    var objective=candidates[0].Item;
                    phrase="awacs_unable";
                    if(objective.HasPosition)
                    {
                        phrase="awacs_vector_objective";
                        fields["objective"]=objective.Name;
                        fields["bearing"]=NumberSpeech.Bearing(GPos.Bearing(snapshot.Player.Position,objective.Position));
                        fields["range"]=RadioText.FormatRange(GPos.Distance2D(objective.Position,snapshot.Player.Position),snapshot.Units);
                    }
                }
            }
            QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,phrase,fields,now);
        }

        private void RespondObjectiveList(Snapshot snapshot,float now,string callsign)
        {
            var fields=VoiceSlots(callsign);
            string key="awacs_no_objective";
            if(snapshot.Objectives.Count>0)
            {
                var descriptions=snapshot.Objectives.OrderBy(o=>o.DistanceM).Take(5).Select(o=>o.Name+(o.HasPosition?", bearing "+NumberSpeech.Bearing(GPos.Bearing(snapshot.Player.Position,o.Position))+", "+RadioText.FormatRange(GPos.Distance2D(o.Position,snapshot.Player.Position),snapshot.Units):""));
                fields["objectives"]=string.Join("; ",descriptions)+(snapshot.Objectives.Count>5?"; and "+(snapshot.Objectives.Count-5)+" more":"");
                key="awacs_objective_list";
            }
            QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,key,fields,now);
        }

        private void RespondVectorHome(Snapshot snapshot,float now,string callsign)
        {
            _experienceSnapshot=snapshot;
            string transmission = null;
            bool recorded=PlayerRecoveryPolicy.Nearest(snapshot,out var recovery)&&PlayerRecoveryPolicy.RegisterVector(snapshot,recovery,callsign,false,false,out transmission,false);
            if(recorded&&QueueExperienceText(transmission,snapshot,VoiceResponsePriority,recovery.InstanceId))return;
            var fields=VoiceSlots(callsign);string key="awacs_unable";
            if(TryGetHomeBase(snapshot,out var home,out float range))
            {
                key="awacs_vector_home";fields["awacs"]=_config.AwacsCallsign.Value;
                fields["bearing"]=NumberSpeech.Bearing(GPos.Bearing(snapshot.Player.Position,home.Position));fields["range"]=RadioText.FormatRange(range,snapshot.Units);
            }
            QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,key,fields,now);
        }

        private bool QueueVoiceResponse(RadioRole role, RadioEventType type, string phraseKey, IDictionary<string, string> slots, float now)
        {
            string text=_phrases.Render(phraseKey,slots);
            string recordedVoice=PrepareRecorded(role,type,phraseKey,slots,0,ref text);
            return QueueText(role, type, text, now, VoiceResponsePriority, 4f, 0f, false,
                duplicateWindowSeconds: VoiceResponseDuplicateWindowSeconds, bypassStartupHold: true,recordedVoice:recordedVoice);
        }

        private bool QueueRecordedController(string key,string fallback,float now)
        {
            var slots=VoiceSlots(_config.EffectivePlayerCallsign);slots["recorded_delivery"]="composed";
            if(RecordedRadioLibrary.Current.TryPick("overlord",key,slots,out RecordedRadioLine line)||
                RecordedRadioLibrary.Current.TryPick("overlord",fallback,slots,out line))
                return QueueText(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,line.Text,now,VoiceResponsePriority,5f,0f,false,
                    bypassStartupHold:true,recordedVoice:Overwatch.Audio.VoicePoolPolicy.Prefix+RecordedRadioLibrary.Current.BindSelected(line));
            return QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,"say_again_awacs",slots,now);
        }

        private void QueueContact(Snapshot snapshot,ContactInfo contact,RadioEventType type,string phraseKey,int priority,float duration,float cooldown,bool force=false,string callsignOverride=null)
        {
            float distance=GPos.Distance2D(contact.Position,snapshot.Player.Position);
            float offset=AbsDelta(contact.HeadingDeg,GPos.Bearing(contact.Position,snapshot.Player.Position));
            var aspect=offset<45?ContactAspect.Hot:offset>135?ContactAspect.Cold:ContactAspect.Flanking;
            if(!force&&!ShouldConveyContactInfo(contact.Id,snapshot.Time,distance,aspect))return;
            string pilot=callsignOverride??_config.EffectivePlayerCallsign;
            bool composed=false,accepted;
            string recorded=null;
            if(_config.RecordedCasBriefings.Value&&(phraseKey=="awacs_picture"||phraseKey=="awacs_vector"))composed=RecordedControllerReports.Contact(snapshot,contact,phraseKey=="awacs_vector",pilot,_config.AwacsCallsign.Value,out recorded);
            float repeatWindow=force?VoiceResponseDuplicateWindowSeconds:DuplicateWindowSeconds;
            if(composed)accepted=QueueText(RadioRole.Awacs,type,recorded,snapshot.Time,priority,duration,cooldown,false,repeatWindow,subjectId:contact.Id,bypassStartupHold:force);
            else
            {
                var fields=VoiceSlots(pilot);
                fields["awacs"]=_config.AwacsCallsign.Value;
                fields["type"]=RadioText.SpokenUnitName(contact.DisplayName);
                fields["bearing"]=NumberSpeech.Bearing(GPos.Bearing(snapshot.Player.Position,contact.Position));
                fields["bearing_clause"]=distance<CloseTargetBearingOmitMeters?"":", bearing "+fields["bearing"];
                fields["range"]=RadioText.FormatRange(distance,snapshot.Units);
                fields["altitude"]=RadioText.FormatAltitude(contact.AltitudeMslM,snapshot.Units);
                fields["altitude_clause"]=contact.IsAircraft?", "+fields["altitude"]:"";
                fields["aspect"]=aspect.ToString().ToLowerInvariant();
                accepted=Queue(RadioRole.Awacs,type,phraseKey,fields,snapshot.Time,priority,duration,cooldown,false,contact.Id,force?(float?)repeatWindow:null,force);
            }
            if(accepted&&contact.Id!=0)_contactInfoLog[contact.Id]=new ContactInfoRecord{Aspect=aspect,RangeM=distance,CalledAt=snapshot.Time};
        }

        /// <summary>All AWACS informational calls about one contact (new contact, picture, vector)
        /// share a cooldown so they do not repeat the same facts back to back. Early repeats are
        /// allowed only when the situation changed: the contact turned hot, or its range moved by
        /// about a quarter.</summary>
        private bool ShouldConveyContactInfo(uint contactId,float now,float rangeM,ContactAspect aspect)
        {
            if(contactId==0||!_contactInfoLog.TryGetValue(contactId,out var previous))return true;
            bool timedOut=previous.CalledAt+_config.ContactInfoCooldownSeconds.Value<=now;
            bool becameHot=previous.Aspect!=ContactAspect.Hot&&aspect==ContactAspect.Hot;
            float change=System.Math.Abs(previous.RangeM-rangeM), threshold=System.Math.Max(2000,previous.RangeM*.25f);
            return timedOut||becameHot||change>=threshold;
        }

        /// <summary>Drops queued calls of one type and stops its playing/pending audio —
        /// the standard way to retire a whole call type at once.</summary>
        private void CancelTransmissions(RadioEventType type)
        {
            _queue.RemoveAll(item => item.Type == type);
            _output.StopTransmissions(type);
        }

        private void CancelVectorCalls()
        {
            CancelTransmissions(RadioEventType.VectorToTarget);
        }

        private static bool IsContactInfoCall(RadioEventType type)
        {
            return type == RadioEventType.NewContact ||
                   type == RadioEventType.PictureUpdate ||
                   type == RadioEventType.RequestedPicture ||
                   type == RadioEventType.VectorToTarget;
        }

        private bool IsKnownDestroyed(uint subjectId)
        {
            return subjectId != 0 &&
                   (_announcedDestroyedUnits.Contains(subjectId) || _announcedPlayerKills.Contains(subjectId));
        }

        private void RemoveQueuedContactCalls(uint subjectId)
        {
            if(subjectId!=0)
                foreach(int position in Enumerable.Range(0,_queue.Count).Where(i=>_queue[i].SubjectId==subjectId&&IsContactInfoCall(_queue[i].Type)).Reverse().ToArray())_queue.RemoveAt(position);
        }

        private bool Queue(RadioRole role,RadioEventType type,string phraseKey,IDictionary<string,string> slots,float now,int priority,float displaySeconds,float cooldownSeconds,bool urgent,uint subjectId=0,float? duplicateWindowSecondsOverride=null,bool bypassStartupHold=false)
        {
            string spoken=_phrases.Render(phraseKey,slots);
            string actor=PrepareRecorded(role,type,phraseKey,slots,subjectId,ref spoken);
            bool denied=role==RadioRole.Game&&type==RadioEventType.GroundSupportHail&&!_groundSupport.AllowsHail(subjectId,spoken,now);
            if(denied){_groundSupport.SuppressRepeatedHail(subjectId,now);return false;}
            bool accepted=QueueText(role,type,spoken,now,priority,displaySeconds,cooldownSeconds,urgent,duplicateWindowSecondsOverride??DuplicateWindowSeconds,subjectId:subjectId,bypassStartupHold:bypassStartupHold,recordedVoice:actor);
            if(!accepted)return false;
            _groundSupport.PlanStatusSpeech(subjectId,type,spoken);
            _groundSupport.PlanDeathSpeech(subjectId,type,spoken,actor);
            _groundSupport.PlanCounterBatterySpeech(subjectId,type,spoken);
            PlanTacticalRoutineSpeech(subjectId,type,spoken);
            return true;
        }

        private string PrepareRecorded(RadioRole role,RadioEventType type,string phrase,IDictionary<string,string> slots,uint subjectId,ref string text)
        {
            if(!_config.RecordedRadioEnabled.Value || !_config.VoicePoolEnabled.Value) return null;
            if(phrase.StartsWith("broken_arrow_",System.StringComparison.Ordinal)){
                if(slots!=null&&slots.TryGetValue("broken_arrow_voice",out string pinned)&&slots.TryGetValue("broken_arrow_text",out string spoken)&&RecordedRadioLibrary.Current.IsPrepared(pinned,spoken)){text=spoken;return Overwatch.Audio.VoicePoolPolicy.Prefix+pinned;}
                text=null;return null;
            }
            bool pilotTraffic=role==RadioRole.Game&&(type==RadioEventType.BattlefieldChatter||type==RadioEventType.FriendlyWeaponCall||type==RadioEventType.FriendlyDefensiveCall);
            if(pilotTraffic&&!PilotEventMemory.ChatterAllowed(subjectId)){text=null;return null;}
            if(pilotTraffic){slots=slots==null?new Dictionary<string,string>():new Dictionary<string,string>(slots);if(!slots.ContainsKey("recorded_delivery"))slots["recorded_delivery"]=type==RadioEventType.FriendlyDefensiveCall?"urgent":"composed";}
            if(role==RadioRole.Tower){slots=slots==null?new Dictionary<string,string>():new Dictionary<string,string>(slots);slots["tower_station"]=Overwatch.Audio.ProductionCast.Current.TowerStation??"";}
            if(role==RadioRole.Awacs&&phrase=="awacs_support_handoff"){slots=slots==null?new Dictionary<string,string>():new Dictionary<string,string>(slots);slots["recorded_delivery"]="composed";}
            string key=RecordedRadioPolicy.Key(phrase,slots);
            if(key==null){if(pilotTraffic)text=null;return null;}
            string speakerText=text;
            if(role==RadioRole.Game && slots!=null && slots.TryGetValue("ground_callsign",out string ground)) speakerText=ground;
            string voice=pilotTraffic&&slots!=null&&slots.TryGetValue("type",out string capturedPilot)
                ?Overwatch.Audio.ProductionCast.Current.CapturedPilotVoice(capturedPilot)
                :Overwatch.Audio.ProductionCast.Current.SelectRecorded(role,type,speakerText,subjectId)
                ??Overwatch.Audio.VoicePoolPolicy.Select(role,type,speakerText,subjectId);
            if(voice==null || !voice.StartsWith(Overwatch.Audio.VoicePoolPolicy.Prefix)){if(pilotTraffic){_log.LogInfo("Pilot chatter has no recorded cast; suppressed generic substitution: "+speakerText);text=null;}return null;}
            string profile=voice.Substring(Overwatch.Audio.VoicePoolPolicy.Prefix.Length);
            bool hail=role==RadioRole.Game&&type==RadioEventType.GroundSupportHail;
            bool safeStanddown=role==RadioRole.Awacs&&(phrase=="awacs_ground_support_inactive"||phrase=="awacs_ground_support_contact_lost"||phrase=="awacs_ground_support_standdown");
            RecordedRadioLine selected=null;bool picked=phrase=="awacs_support_handoff"&&RecordedRadioLibrary.Current.TryPickOriginalHandoff(profile,slots,out selected);
            if(!picked)picked=RecordedRadioLibrary.Current.TryPickFresh(profile,key,slots,hail?(System.Predicate<RecordedRadioLine>)(line=>_groundSupport.AllowsHail(subjectId,line.Text,_pilotNow,voice)):null,out selected);
            if(!picked&&safeStanddown){var genericSlots=slots==null?new Dictionary<string,string>():new Dictionary<string,string>(slots);genericSlots["recorded_delivery"]="composed";picked=RecordedRadioLibrary.Current.TryPick(profile,phrase+"_generic",genericSlots,out selected);}
            if(!picked){
                if(safeStanddown){_log.LogInfo("Recorded Overwatch stand-down unavailable; held live-voice fallback: "+phrase);text=null;return null;}
                if(pilotTraffic){_log.LogInfo("Pilot chatter recording unavailable; suppressed generic substitution: "+profile+"/"+key);text=null;}
                if(hail&&RecordedRadioLibrary.Current.HasMatching(profile,key,slots)){_groundSupport.SuppressRepeatedHail(subjectId,_pilotNow);text=null;}
                return null;}
            // A generic bank take must not erase an aircraft's map/radio identity.
            if(pilotTraffic && slots!=null && slots.TryGetValue("type",out string aircraftName) &&
                !VoiceIntentParser.ContainsSpokenCallsign(selected.Text,aircraftName) &&
                selected.Text.IndexOf(aircraftName,System.StringComparison.OrdinalIgnoreCase)<0){text=null;return null;}
            text=selected.Text;
            if(role==RadioRole.Game)_groundSupport.PlanRecordedSpeech(subjectId,type,selected);
            if(role==RadioRole.Game&&(type==RadioEventType.BattlefieldChatter||type==RadioEventType.FriendlyWeaponCall)&&slots!=null&&slots.TryGetValue("type",out string pilotIdentity)&&Overwatch.Audio.ProductionCast.Current.CapturedPilotVoice(pilotIdentity)!=null)PlanPilotChatter(subjectId,text);
            _log.LogInfo("Recorded reply: " + profile + "/" + key);
            // Preserve the exact selected delivery even when two takes share words.
            return Overwatch.Audio.VoicePoolPolicy.Prefix+RecordedRadioLibrary.Current.BindSelected(selected);
        }

        private bool QueueText(RadioRole role,RadioEventType type,string text,float now,int priority,float displaySeconds,float cooldownSeconds,bool urgent,float duplicateWindowSeconds=DuplicateWindowSeconds,float availableAt=float.NegativeInfinity,uint subjectId=0,bool bypassStartupHold=false,string recordedVoice=null)
        {
            if(string.IsNullOrWhiteSpace(text)||!RadioRoles.AllowsPlayerSpeech(_config,role,type))return false;
            if(role==RadioRole.Tower&&LocalTowerOffline()&&!TowerIncidentPlayback.IsIncident(type))return false;
            if(_queue.IsDuplicate(text,now,duplicateWindowSeconds)||!urgent&&_queue.IsOnCooldown(type,now,cooldownSeconds))return false;
            var net=RadioNetPolicy.For(role,type);
            bool routine=!urgent&&IsReducedRoutineCandidate(role,type,priority);
            bool controlled=_config.ReducedRadioCongestion.Value;
            if(!_radioCongestion.CanQueue(controlled,routine,net,now))
            {
                if(_easter.Scene==1&&_easter.Step==0&&(type==RadioEventType.EasterEggControl||type==RadioEventType.EasterEggChatter))_easter.NextTurn=System.Math.Max(_easter.NextTurn,_radioCongestion.NextAllowed(net));
                return false;
            }
            bool separate=_config.RadioNetsEnabled.Value&&_config.IndependentRadioNets.Value;
            bool important=priority>BattlefieldChatterPriority;
            if(important)
            {
                if((!separate||net==RadioNet.Air)&&type!=RadioEventType.BattlefieldChatter)CancelTransmissions(RadioEventType.BattlefieldChatter);
                if((!separate||net==RadioNet.Tactical)&&type!=RadioEventType.GroundRoutineChatter)CancelTransmissions(RadioEventType.GroundRoutineChatter);
            }
            var item=new PendingTransmission();
            item.Text=text;item.RecordedVoice=recordedVoice;item.SubjectId=subjectId;
            item.Role=role;item.Type=type;item.Channel=net;item.Priority=priority;
            item.CreatedAt=now;item.AvailableAt=System.Math.Max(now,availableAt);
            item.DisplaySeconds=CalculateDisplaySeconds(text,displaySeconds);
            item.ExpiresAt=item.AvailableAt+System.Math.Max(15,item.DisplaySeconds+10);
            item.BypassStartupHold=bypassStartupHold;item.ReducedRoutine=routine;
            bool held=role==RadioRole.Awacs&&!bypassStartupHold&&_startupGate.ShouldHoldAwacs(now,urgent);
            if(urgent)_queue.RemoveAll(old=>{bool replaced=old.Priority<priority&&(!separate||old.Channel==net);if(replaced&&old.Type>=RadioEventType.ExternalCommand)Overwatch.Api.ApiHub.Completion.Dropped(old.Text);return replaced;});
            if(held)_startupGate.HoldAwacs(item);
            else if(!_queue.Add(item))return false;
            // Admission, rather than a failed attempt, consumes a cooldown/history entry.
            _queue.MarkQueued(text,type,now);
            _radioCongestion.Queued(controlled,routine,net,now);
            return true;
        }

        private void RecordHeardTransmission(RadioRole role, RadioEventType type, string text, string station)
        {
            var world = RadioRuntime.RecognitionSnapshot;
            if (world == null || !world.InMission || !world.Player.Valid) return;
            if (role == RadioRole.Tower)
            {
                _stationTransmissionHistory.Record(VoiceStation.Tower, text, world.Time, station);
                _towerAcknowledgement.Observe(type, text, _aircraftInstanceId, _config.EffectivePlayerCallsign, world.Time);
            }
            else if (role == RadioRole.Awacs)
                _stationTransmissionHistory.Record(VoiceStation.Awacs, text, world.Time, station);
        }

        private void ProcessQueue(float now)
{
    for (int budget = MaxTransmissionsPerTick; budget > 0 && _queue.Count != 0; --budget)
    {
        if (!_queue.TrySelectNext(now, item => DiscardAtDispatch(item, now),
            item => StartupRadioGate.IsAwacsHoldCandidate(item) && _startupGate.ShouldHoldAwacs(now, false),
            _startupGate.HoldAwacs, out var selected)) break;
        PublishTransmission(selected);
        if (IsContactInfoCall(selected.Type)) RemoveQueuedContactCalls(selected.SubjectId);
        if (selected.Type == RadioEventType.GroundSupportHail) _groundSupport.StartHailCooldown(now);
    }
}
private bool DiscardAtDispatch(PendingTransmission item, float now)
{
    if (StaleProcedureClearance(item.Type)) {
        _log.LogInfo("Tower reply withheld after traffic changed: "+item.Type+"; "+item.Text);
        if(_procedureSnapshot!=null&&UseDeckPadTower(_procedureSnapshot)&&TryDeckPadBase(_procedureSnapshot,out var deck)) {
            if(item.Type==RadioEventType.TowerTakeoff&&_procedureSnapshot.Player.Grounded)
                QueueDeckPad("hold",_procedureSnapshot,deck,_config.EffectivePlayerCallsign);
            else if(item.Type==RadioEventType.TowerFinal&&!_procedureSnapshot.Player.Grounded)
                QueueDeckPad("continue",_procedureSnapshot,deck,_config.EffectivePlayerCallsign);
            _output.ShowSubtitle(RadioRole.System,"Deck traffic changed. Clearance withheld; await a new clearance.",8);
        }
        return true;
    }
    if (item.Role == RadioRole.Tower && !TowerIncidentPlayback.IsIncident(item.Type) && LocalTowerOffline()) return true;
    if (IsContactInfoCall(item.Type) && IsKnownDestroyed(item.SubjectId)) return true;
    return _config.ReducedRadioCongestion.Value && item.ReducedRoutine && now > item.CreatedAt + 10;
}
private void PublishTransmission(PendingTransmission item)
{
    _log?.LogInfo("[" + item.Role + "] " + item.Text);
    if (_output is IPriorityRadioOutput priority)
    {
        int rank = Overwatch.Audio.RadioSpeechPriority.ForDispatch(item.Type, item.Priority);
        priority.TransmitPriority(item.Role, item.Type, item.Text, item.DisplaySeconds, item.SubjectId, item.RecordedVoice, rank);
        return;
    }
    if (item.RecordedVoice != null && _output is IRecordedRadioOutput recorded)
        recorded.TransmitRecorded(item.Role, item.Type, item.Text, item.DisplaySeconds, item.SubjectId, item.RecordedVoice);
    else if (_output is ISpeakerRadioOutput speaker)
        speaker.TransmitSpeaker(item.Role, item.Type, item.Text, item.DisplaySeconds, item.SubjectId);
    else _output.Transmit(item.Role, item.Type, item.Text, item.DisplaySeconds);
}

        private Dictionary<string, string> CommonSlots()
        {
            return Slots(
                "callsign", _config.EffectivePlayerCallsign,
                "awacs", _config.AwacsCallsign.Value);
        }

        private Dictionary<string, string> TowerSlots(AirbaseInfo home)
        {
            Dictionary<string, string> slots = CommonSlots();
            slots["runway"] = RadioText.FormatRunway(home);
            return slots;
        }

        private Dictionary<string,string> LandingClearanceSlots(Snapshot snapshot,string sourceText,bool carrier)
        {
            string named=carrier?"":RadioText.ExtractRunwayName(sourceText);
            if(!carrier&&named.Length==0&&TryGetHomeBase(snapshot,out var runway,out _))return TowerSlots(runway);
            var fields=CommonSlots();
            if(!carrier)fields["runway"]=named.Length==0?"":" runway "+RadioText.SpeakRunway(named);
            return fields;
        }

        private static Dictionary<string,string> Slots(params string[] pairs)
        {
            var result=new Dictionary<string,string>(System.StringComparer.Ordinal);
            if(pairs==null)return result;
            if(pairs.Length%2!=0)throw new System.ArgumentException("Radio slots require key/value pairs.");
            foreach(int position in Enumerable.Range(0,pairs.Length/2))result[pairs[2*position]]=pairs[2*position+1]??"";
            return result;
        }

        private bool TryNearestContact(Snapshot snapshot,uint excludeId,out ContactInfo nearest)
        {
            var candidates=snapshot.Contacts.Where(c=>c.Observed&&c.Id!=excludeId).OrderBy(c=>GPos.Distance2D(c.Position,snapshot.Player.Position)*(c.IsAircraft?.75f:1f)).ThenBy(c=>c.Id).Take(1).ToArray();
            nearest=candidates.Length==0?default:candidates[0];
            return candidates.Length!=0;
        }

        private bool TryGetHomeBase(Snapshot snapshot,out AirbaseInfo home,out float distanceM)
        {
            var eligible=snapshot.FriendlyAirbases.Where(b=>TowerVoiceStation.Supports(b)).OrderByDescending(b=>b.InstanceId==_homeAirbaseInstanceId).ThenBy(b=>GPos.Distance2D(b.Position,snapshot.Player.Position)).ThenBy(b=>b.InstanceId).Take(1).ToArray();
            home=eligible.Length>0?eligible[0]:default;
            distanceM=eligible.Length>0?GPos.Distance2D(home.Position,snapshot.Player.Position):float.PositiveInfinity;
            if(eligible.Length==0)return false;
            _homeAirbaseInstanceId=home.InstanceId;_homeAirbaseIsCarrier=home.IsCarrier;
            return true;
        }

        private bool IsCarrierHome(Snapshot snapshot)
        {
            if (TryGetHomeBase(snapshot, out AirbaseInfo home, out float ignoredDistance))
                return home.IsCarrier;

            // Successful-sortie and exit events can arrive after the local-aircraft snapshot has
            // disappeared. Preserve the last confirmed home type so the welcome call still uses
            // carrier phraseology.
            return _homeAirbaseIsCarrier;
        }

        private static bool IsNearAirbase(AirbaseInfo home, float distanceM)
        {
            return distanceM <= Mathf.Max(NearAirbaseMinimumM, home.RadiusM + NearAirbaseRadiusBufferM);
        }

        private static bool IsPointedAt(GPos origin, float headingDeg, GPos target, float toleranceDeg)
        {
            return AbsDelta(headingDeg, GPos.Bearing(origin, target)) <= toleranceDeg;
        }

        private void ResetSession(bool preserveGroundSupport = false)
{
    if (!preserveGroundSupport)
    { ResetNuclearBroadcasts(); _commandAnnouncements.Reset(); _commandBases.Reset(); }
    ResetForAircraft(0);
    _lastDisabledState.Clear(); _announcedDestroyedUnits.Clear();
    _announcedPlayerKills.Clear(); _warnedMissiles.Clear(); _announcedContacts.Clear();
    _chatter.Disable();
    if (!preserveGroundSupport) _groundSupport.Disable();
}

        private void ResetForAircraft(int aircraftInstanceId)
{
    _aircraftInstanceId = aircraftInstanceId;
    ClearCombatTaskSelection(); _operations.ClearTask();
    if (aircraftInstanceId == 0)
    {
        _operations.Reset(); FriendlyAircraftLookPatch.Clear();
        if (RadioRuntime.RecognitionSnapshot == null || !RadioRuntime.RecognitionSnapshot.InMission) FriendlyTacticalRegistry.Current.Reset();
    }
    ResetSortieProcedures(); ResetSortieRadio();
    _tacticalFacts.Reset(); _nextRoutineScan = 0; _plannedRoutine = null;
    _criticalThreatTimes.Clear(); _nextCriticalThreatAt = 0;
    PilotEventMemory.Reset(); PilotRtbMemory.Current.Reset(); TacticalCombatEvidence.Current.Reset();
}
private void ResetSortieProcedures()
{
    ResetApproachControl(); ResetEmergencyArrival(); ResetPlayerExperience();
    _towerProcedure.Reset(); MultiplayerRadio.ReleaseTowerTraffic(); _deckPad.Reset();
    _departureConfirmation = default;
    _towerPermit = null; _procedureSnapshot = null;
    _towerQueueActualAhead = _towerQueueActualPosition = _towerQueueAhead = _towerQueuePosition = 0;
    _towerQueueAnnounced = -999;
    _homeAirbaseInstanceId = 0; _homeAirbaseIsCarrier = false;
    _stableGrounded = null; _airborneTicks = _groundedTicks = 0;
    _airborneAnnounced = _takeoffClearanceAnnounced = _landedAnnounced = _finalAnnounced = _approachAnnounced = false;
    _destroyedAudioStopped = _ejectionAnnounced = _successfulAirportLanding = false;
    _approachInbound.Reset(); _rtbInbound.Reset(); _rtbFuelAnnounced = false;
}
private void CompleteControllerCheckIn()
        {
            _checkInReminderDue = float.PositiveInfinity;
            _awaitingAwacsCheckIn = false;
            _output.ClearAwacsCheckInPrompt();
            _checkedInThisSortie = true;
        }
        private void ResetSortieRadio()
{
    _conversationAircraft = 0; _lastAwacsConversationAt = -100;
    _towerAcknowledgement.Clear(); _towerReplyContext.Clear();
    _output.ClearAwacsCheckInPrompt(); _awaitingAwacsCheckIn = _checkedInThisSortie = false;
    _checkInReminderDue = float.PositiveInfinity;
    _flightMissionRole = FlightMissionRole.None; _awacsTrafficMode = AwacsTrafficMode.Normal; _routineAwacsQuiet = false;
    _lastMissileWarnAt = float.NegativeInfinity; _suppressPictureUntil = _suppressRoutineAwacsUntil = 0;
    _queue.Clear(); _queue.ClearDedupLog(); _contactInfoLog.Clear(); ClearPlayerWeaponHoldState();
    _startupGate.Reset(); _readbacks.Clear(); ClearTowerReadbackPrompts();
    _stationTransmissionHistory.Clear(); _groundSupport.ResetHailTimers(); _chatter.Reset();
}

        private void ClearPlayerWeaponHoldState()
        {
            _heldPlayerWeaponCalls.Clear();
            _playerWeaponCallsSeenThisTick.Clear();
            _stalePlayerWeaponCalls.Clear();
        }

        private void LogSnapshot(Snapshot snapshot)
        {
            if (snapshot.Time < _nextSnapshotLogTime)
                return;

            _nextSnapshotLogTime = snapshot.Time + 5f;
            _log.LogDebug($"Snapshot: player={snapshot.Player.AircraftName} pos=({snapshot.Player.Position.x:0},{snapshot.Player.Position.y:0},{snapshot.Player.Position.z:0}) hdg={snapshot.Player.HeadingDeg:0} speed={snapshot.Player.SpeedMs:0} contacts={snapshot.Contacts.Count} emitters={snapshot.RadarEmitters.Count} missiles={snapshot.MissileThreats.Count} bases={snapshot.FriendlyAirbases.Count}");
        }

        private static float CalculateDisplaySeconds(string text,float requestedSeconds) => System.Math.Max(requestedSeconds,System.Math.Min(MaxDisplaySeconds,System.Math.Max(MinDisplaySeconds,ReadBaseSeconds+ReadSecondsPerWord*RadioText.CountWords(text))));

        private static float AbsDelta(float a, float b)
        {
            return Mathf.Abs(Mathf.DeltaAngle(a, b));
        }

        private enum ContactAspect
        {
            Hot,
            Flanking,
            Cold
        }

        private enum AwacsTrafficMode
        {
            Normal,
            Quiet,
            Winchester
        }

        private struct ContactInfoRecord
        {
            public float CalledAt;
            public float RangeM;
            public ContactAspect Aspect;
        }
    }
}
