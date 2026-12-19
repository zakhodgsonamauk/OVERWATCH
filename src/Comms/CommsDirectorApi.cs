using System;
using Overwatch.Api;
using Overwatch.Audio;
using Overwatch.Game;

namespace Overwatch.Comms
{
    /// <summary>Glue between the public plug-in point (src/Api) and the director's own queue. Passive until a plug-in
    /// subscribes or calls: with nothing queued, nothing registered and ExternalAuthority off, every method here returns
    /// immediately.</summary>
    internal sealed partial class CommsDirector : ISpeakSink
    {
        private readonly AreaMissionBoard _areaMissions = new AreaMissionBoard();
        private int _apiMissionInstance = int.MinValue;
        private bool _apiWired;
        private readonly PlayerAvailabilityTracker _availability = new PlayerAvailabilityTracker();
        private int _availabilityAircraft;

        /// <summary>Tells the public event what the player said or did; raised once per change, on the main thread.</summary>
        private void ObserveAvailability(AvailabilityEvent e, string text)
        { if (_apiWired) _availability.Observe(_config.EffectivePlayerCallsign, e, text); }

        private static AvailabilityEvent AvailabilityOf(VoiceIntent intent, string text)
        {
            if (PlayerAvailabilityPolicy.IsAvailableForTasking(text)) return AvailabilityEvent.AvailableForTasking;
            switch (intent.Kind)
            {
                case VoiceIntentKind.DeclareWinchester: return AvailabilityEvent.Winchester;
                case VoiceIntentKind.ReportReturnToBase: return AvailabilityEvent.ReturnToBase;
                case VoiceIntentKind.CheckIn: case VoiceIntentKind.SetMissionRole: return AvailabilityEvent.CheckIn;
                case VoiceIntentKind.ReportAirborne: return intent.Station == VoiceStation.Tower ? AvailabilityEvent.None : AvailabilityEvent.Takeoff;
                default: return AvailabilityEvent.None;
            }
        }

        private void DrainApi(Snapshot snapshot)
        {
            ApplyPendingHotState(snapshot);
            if (!_apiWired)
            {
                _apiWired = true;
                ApiHub.OnError = e => _log?.LogWarning("Plug-in handler failed: " + e.GetType().Name + ": " + e.Message);
                ApiHub.ApplyConfigDefault(_config.ExternalTaskingAuthority.Value);
                ApiHub.CallsignSource = () => _config.EffectivePlayerCallsign;
                ApiHub.PictureSource = () => _sharedSnapshot;
                ApiHub.Tuning = RadioNetPanelTuning.Instance;
                ApiHub.Completion.OnError = ApiHub.OnError;
                _availability.Raise = ApiHub.RaiseAvailability;
                _areaMissions.Say = text => QueueText(RadioRole.Awacs, RadioEventType.VoiceCommandResponse, text, _pilotNow,
                    VoiceResponsePriority, 7f, 0f, false, duplicateWindowSeconds: 0, bypassStartupHold: true);
            }
            ApiHub.Available = true;
            if (_apiMissionInstance != snapshot.MissionInstanceId)
            {
                if (_apiMissionInstance != int.MinValue) { _areaMissions.CancelAll("mission changed"); ApiHub.Completion.DropAll(); }
                _apiMissionInstance = snapshot.MissionInstanceId;
                _availability.Reset();
            }
            if (_availabilityAircraft != snapshot.Player.AircraftInstanceId) { _availabilityAircraft = snapshot.Player.AircraftInstanceId; _availability.ResetGround(); }
            _availability.ObserveGrounded(_config.EffectivePlayerCallsign, snapshot.Player.Valid, snapshot.Player.Grounded, snapshot.Time);
            ApiHub.DrainSpeech(this);
            while (ApiHub.TryDequeueInterpret(out var interpret))
                ApiHub.RunInterpret(interpret, t => RunInterpret(snapshot, t));
            while (ApiHub.TryDequeueMission(out var request))
            {
                if (request.Remove) _areaMissions.Remove(request.Id, "removed");
                else _areaMissions.Add(request, snapshot.Time);
            }
            if (_areaMissions.Missions.Count > 0)
                _areaMissions.Tick(snapshot, _config.EffectivePlayerCallsign, _config.AwacsCallsign.Value);
        }

        /// <summary>OVERWATCH's normal handling of a transcript a plug-in handed back (OverwatchApi.Interpret).</summary>
        private void RunInterpret(Snapshot world, OverwatchTranscript t)
        {
            if (!_config.Enabled.Value || !world.InMission || !world.Player.Valid) { _log.LogInfo("Interpret ignored: no mission or no aircraft."); return; }
            RadioNet net = ApiMap.InterpretNet(t.Net, t.Station);
            _log.LogInfo("Interpret by plug-in: " + RadioNetPolicy.Name(net) + ": " + t.Text);
            HandleMicrophoneCommand(world, t.Text, world.Time, net, world.Time, 0);
        }

        bool ISpeakSink.Speak(OverwatchStation station, OverwatchNet net, string text, int directorPriority, bool urgent,
            float displaySeconds, string speaker)
        {
            RadioRole role = station == OverwatchStation.Awacs ? RadioRole.Awacs : station == OverwatchStation.Tower ? RadioRole.Tower : RadioRole.Game;
            RadioEventType type = net == OverwatchNet.Hq ? RadioEventType.ExternalHq : net == OverwatchNet.Tactical ? RadioEventType.ExternalTactical : net == OverwatchNet.Air ? RadioEventType.ExternalAir :
                net == OverwatchNet.Tower ? RadioEventType.ExternalTower : RadioEventType.ExternalCommand;
            string voice = SyntheticVoice.VoiceFor(string.IsNullOrWhiteSpace(speaker) ? station.ToString() : speaker);
            return QueueText(role, type, text, _pilotNow, directorPriority, displaySeconds, 0f, urgent, bypassStartupHold: true, recordedVoice: voice);
        }

        private static OverwatchNet ApiNet(RadioNet net)
        {
            return net == RadioNet.Tactical ? OverwatchNet.Tactical : net == RadioNet.Air ? OverwatchNet.Air : net == RadioNet.Tower ? OverwatchNet.Tower : net == RadioNet.Hq ? OverwatchNet.Hq : OverwatchNet.Command;
        }

        private OverwatchTranscript ApiTranscript(string text, RadioNet net, VoiceStation station, float time)
        {
            var t = new OverwatchTranscript { Text = text, Net = ApiNet(net), Time = time };
            t.Station = station == VoiceStation.Awacs ? OverwatchStation.Awacs : station == VoiceStation.Tower ? OverwatchStation.Tower :
                net == RadioNet.Tactical ? OverwatchStation.Ground : OverwatchStation.Command;
            t.AddressedTo = station == VoiceStation.Awacs ? _config.AwacsCallsign.Value ?? "" : station == VoiceStation.Tower ? RadioNetPanel.TowerStation ?? "" : "";
            return t;
        }

        /// <summary>True when a plug-in claimed the transcript; OVERWATCH then does not interpret or answer it.</summary>
        private bool ApiHeard(string text, RadioNet net, float time)
        {
            if (ApiHub.Heard == null || ApiHub.Interpreting) return false;
            var intent = VoiceIntentParser.Parse(text, _config.AwacsCallsign.Value, _config.EffectivePlayerCallsign);
            return ApiHub.Hear(ApiTranscript(text, net, intent.StationAddressed ? intent.Station : VoiceStation.Unspecified, time));
        }

        /// <summary>True when a plug-in claimed a transcript OVERWATCH could not match; no "unable" or "say again" is queued.</summary>
        private bool ApiUnmatched(string text, RadioNet net, VoiceStation station, float time)
        {
            if (ApiHub.Unmatched == null) return false;
            return ApiHub.Unmatch(ApiTranscript(text, net, station, time));
        }
    }
}

namespace Overwatch.Comms
{
    internal sealed partial class CommsDirector
    {
        /// <summary>Area missions from the plug-in point show on the TASK board as assigned missions.</summary>
        void AppendAreaMissionRows(System.Collections.Generic.List<MapTaskRow> rows)
        {
            foreach (var m in _areaMissions.Missions)
            {
                bool live = m.Coord.Active;
                rows.Add(new MapTaskRow { Key = MapTaskBoardPolicy.Key(MapTaskKind.Mission, 0xA0000000u + (uint)m.Id), Kind = MapTaskKind.Mission,
                    TargetId = live ? m.Coord.TargetId : 0xA0000000u + (uint)m.Id, TargetIds = live ? System.Linq.Enumerable.ToArray(m.Coord.TargetIds) : null, Role = m.Role,
                    Callsign = string.IsNullOrEmpty(m.Issuer) ? _config.AwacsCallsign.Value : m.Issuer,
                    Title = MissionTaskCoordinator.Name(m.Role).ToUpperInvariant() + (string.IsNullOrEmpty(m.Issuer) ? "" : " / " + m.Issuer),
                    Description = (string.IsNullOrEmpty(m.Reason) ? "" : m.Reason + ". ") + (live ? m.Coord.Label : "Area mission: AWACS is searching for detected targets."),
                    Position = live ? m.Coord.Position : m.Centre, HasPosition = MapTaskBoardPolicy.Finite(live ? m.Coord.Position : m.Centre), Assigned = true, Priority = 1 });
            }
        }
    }
}
