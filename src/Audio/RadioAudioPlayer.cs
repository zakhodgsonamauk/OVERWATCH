using Overwatch.Comms;
using Overwatch.Game;
using Overwatch.Speech;
using BepInEx.Logging;
using System.Collections.Generic;
using UnityEngine;

namespace Overwatch.Audio
{
    /// <summary>Main-thread playback orchestrator: takes ready TTS clips from the pipeline,
    /// plays them on AudioSources with the radio effect, shows subtitles, and schedules the
    /// player's automatic replies. All cross-thread TTS state lives in RecordedSpeechPipeline.</summary>
    internal sealed class RadioAudioPlayer : IRadioOutput, IClearancePromptOutput, ISpeakerRadioOutput, IRecordedRadioOutput, IPriorityRadioOutput
    {
        internal System.Action<RadioRole, RadioEventType, string, string> SpeechHeard;
        private const float PendingSpeechSeconds = 90f;
        private const float ContactInfoLifetimeSeconds = 12f;
        private const float BattlefieldChatterLifetimeSeconds = 10f;

        private Config _config;
        private ManualLogSource _log;
        private RecordedAudioProvider _client;
        private SidecarSupervisor _sidecar;
        private GameObject _host;
        private readonly List<ActiveTransmission> _activeSources = new List<ActiveTransmission>(4);
        private readonly RecordedSpeechPipeline _pipeline = new RecordedSpeechPipeline();
        private readonly AcknowledgementQueue _acknowledgements = new AcknowledgementQueue();
        private readonly PlayerResponsePolicy _responsePolicy = new PlayerResponsePolicy();
        private readonly SubtitleOverlay _subtitles = new SubtitleOverlay();
        private readonly SidecarStatusHud _statusHud = new SidecarStatusHud();
        private readonly GroundSupportPlaybackGate _groundSupportPlaybackGate = new GroundSupportPlaybackGate();
        private readonly SupportExchangePlaybackGate _supportExchange=new SupportExchangePlaybackGate();
        private RadioEffectProcessor _effect;
        private readonly NaturalRadioDelivery _delivery = new NaturalRadioDelivery();
        private readonly HashSet<string> _loggedVoices = new HashSet<string>();
        private float _clock;
        private int _lastClockFrame = -1;
        private bool _paused;
        private bool _playbackLogged;
        private bool _pushToTalkActive;
        private float _nextChannelStart;
        private bool _missileAlertsEnabled = true;
        private bool _forceCancel;
        private bool IndependentNets=>_config!=null&&_config.RadioNetsEnabled.Value&&_config.IndependentRadioNets.Value&&RadioNetPanel.Active;
        private readonly float[] _netNextStart=new float[RadioNetPolicy.SlotCount];

        public void Initialize(Config config, GameObject host, ManualLogSource log)
        {
            _config = config;
            _subtitles.Configure(config);
            _log = log;
            try {
                RecordedRadioLibrary.Load(System.IO.Path.Combine(ContentPaths.Root, "RecordedRadio"));
                log.LogInfo("Recorded radio library: " + RecordedRadioLibrary.Current.Count + " clips loaded.");
                ProductionCast.Load(ContentPaths.Root);
                log.LogInfo("Production cast: " + ProductionCast.Current.Count + " exact identity assignments loaded.");
            } catch (System.Exception error) { log.LogWarning("Recorded radio library unavailable: " + error.Message); }
            try {
                CasComponentLibrary.Load(System.IO.Path.Combine(ContentPaths.Root,"CasComponents"));
                CasComponentLibrary.Enabled=config.RecordedCasBriefings.Value;
                log.LogInfo("Recorded CAS component bank: "+CasComponentLibrary.Current.Count+" clean components loaded.");
            } catch (System.Exception error) {
                CasComponentLibrary.Current=new CasComponentLibrary();
                log.LogWarning("Recorded CAS bank unavailable; retaining existing voices: "+error.Message);
            }
            SyntheticVoice.Configure(config, log);
            _client = new RecordedAudioProvider(config);
            _sidecar = new SidecarSupervisor(config, log);
            _effect = new RadioEffectProcessor(config);
            _host = host;
            // The fallback is only invoked from the pipeline's main-thread entry points
            // (Submit/Tick), never from TTS callbacks, so touching the overlay is safe.
            _pipeline.Initialize(_client, log, ShowSubtitleFallback, _effect.CaptureWorker);
        }

        internal SidecarSupervisor Recognition => _sidecar;

        internal void SharedSpeechHeard(MpStationReply reply)
        {
            if (reply == null || reply.Origin != MultiplayerRadio.LocalId) return;
            SpeechHeard?.Invoke(reply.Role, reply.Type, reply.Text, reply.Station);
            if (reply.Role == RadioRole.Tower && SpokenTowerReadbacksEnabled() && TowerReadbackMatcher.TryCreate(reply.Text, out _))
                RadioEventBus.Enqueue(new RadioEvent { Type = RadioEventType.TowerReadbackRequired, Text = reply.Text });
            if (SupportExchangePlaybackGate.IsControllerLead(reply.Type)) _supportExchange.Finished(reply.Text, _clock);
            if (reply.Type == RadioEventType.GroundSupportAcknowledged || reply.Type == RadioEventType.GroundSupportCompleted) _supportExchange.Acknowledged(reply.Text);
            QueueAcknowledgement(ResponseFor(new ReadyClip { Role = reply.Role, Type = reply.Type, Text = reply.Text }));
        }

        public void SetPushToTalkActive(bool active)
        {
            _pushToTalkActive = active;
        }

        public void Transmit(RadioRole role, RadioEventType type, string text, float displaySeconds)
        {
            TransmitSpeaker(role, type, text, displaySeconds, 0);
        }

        public void TransmitSpeaker(RadioRole role, RadioEventType type, string text, float displaySeconds, uint subjectId)
        { SubmitTransmission(role,type,text,displaySeconds,subjectId,null); }
        public void TransmitRecorded(RadioRole role, RadioEventType type, string text, float displaySeconds, uint subjectId, string voice)
        { SubmitTransmission(role,type,text,displaySeconds,subjectId,voice); }
        public void TransmitPriority(RadioRole role,RadioEventType type,string text,float displaySeconds,uint subjectId,string voice,int priority)
        { SubmitTransmission(role,type,text,displaySeconds,subjectId,voice,priority); }
        private void SubmitTransmission(RadioRole role, RadioEventType type, string text, float displaySeconds, uint subjectId, string recordedVoice, int priority = -1)
        {
            if (!RadioRoles.AllowsPlayerSpeech(_config, role, type)) return;
            if (type == RadioEventType.MissileThreat && _config != null && !_config.RadioMissileAlerts.Value)
                return;
            if(SyntheticVoice.Is(recordedVoice)&&MultiplayerRadio.Active&&!MultiplayerRadio.Host)recordedVoice=null; // clients: captions only for synthetic lines
            if (_config == null || _client == null)
            {
                // No speech engine: the line is a caption at most, never audio.
                if (type >= RadioEventType.ExternalCommand) Overwatch.Api.ApiHub.Completion.Dropped(text);
                return;
            }
            if(!GroundSpeechPlayback.IsValid(GroundSpeechPlayback.Capture(subjectId,text)))return;
            string sharedVoice=recordedVoice??(_config.VoicePoolEnabled.Value?VoicePoolPolicy.Select(role,type,text,subjectId):null);
            if((MpStationReply.Shared(role,type)||MultiplayerRadio.Active)&&sharedVoice==null)sharedVoice=VoiceForRole(role);
            if(!SyntheticVoice.Is(recordedVoice)&&!MultiplayerRadio.Outbound(role,type,text,displaySeconds,subjectId,sharedVoice,priority<0?RadioSpeechPriority.ForDispatch(type,0):priority))return;
            if(MultiplayerRadio.Host&&MultiplayerRadio.Public(role,type)&&RadioRuntime.RecognitionSnapshot!=null&&(!RadioRuntime.RecognitionSnapshot.Player.Valid||RadioRuntime.RecognitionSnapshot.Player.Destroyed||RadioRuntime.RecognitionSnapshot.Player.Ejected))return;
            if(!RadioNetPanel.CanReceive(role,type,priority)){NuclearBroadcastPlayback.Cancelled(type,text);_log?.LogInfo(RadioNetPolicy.NotHeardLine(RadioNetPolicy.For(role,type),text));if(type>=RadioEventType.ExternalCommand)Overwatch.Api.ApiHub.Completion.Dropped(text);if(type==RadioEventType.GroundSupportHail)_log?.LogInfo("Support request filtered by selected net "+RadioNetPolicy.Name(RadioNetPanel.Selected)+": "+text);return;}

            // A support broadcast or direct ground exchange must never inherit an automatic
            // "copy" that was prepared for earlier traffic. Without this purge, the old reply
            // can be held behind the ground channel and play immediately after an ETA question.
            if (PlayerResponsePolicy.CancelsOutstandingAutomaticAcknowledgements(type, text))
                CancelOutstandingAutomaticAcknowledgements();

            // Positional AWACS info ages fast; if the clip cannot start playing before the
            // deadline (busy channel, slow TTS), it is dropped instead of played late.
            float deadline = _clock + ClipLifetimeSeconds(type);
            if(SupportExchangePlaybackGate.IsControllerLead(type)||type==RadioEventType.CasBriefing||type==RadioEventType.NavalReply)_log?.LogInfo("Radio task queued: utc="+System.DateTime.UtcNow.ToString("o")+" clock="+_clock+" role="+role+" type="+type+" subject="+subjectId);
            if(type==RadioEventType.SupportHandoff)_supportExchange.Begin(text,_clock);
            if(type==RadioEventType.CounterBatteryControl){var receipt=GroundSpeechPlayback.Capture(subjectId,text);if(receipt!=null&&receipt.CounterBatteryHandoff)_supportExchange.BeginCounterBattery(text,_clock,()=>GroundSpeechPlayback.IsValid(receipt));}
            if(type==RadioEventType.CasSupportComplete){var receipt=GroundSpeechPlayback.Capture(subjectId,text);_supportExchange.BeginCompletion(text,_clock,()=>GroundSpeechPlayback.IsValid(receipt));}
            if(type==RadioEventType.GroundSupportAcknowledged||type==RadioEventType.GroundSupportCompleted){var receipt=GroundSpeechPlayback.Capture(subjectId,text);_supportExchange.ExpectAcknowledgement(text,()=>GroundSpeechPlayback.IsValid(receipt));}
            string voice = sharedVoice;
            if (voice == null) voice = VoiceForRole(role);
            if (recordedVoice == null) voice = _delivery.Apply(voice, role, type, text, _clock, _config.OccasionalHesitations.Value);
            if (_loggedVoices.Add(voice)) _log?.LogInfo($"Radio voice selected: {voice}");
            _pipeline.Submit(role, type, voice, text, displaySeconds, deadline, _clock, GroundSpeechPlayback.Capture(subjectId,text), priority);
        }

        internal void TransmitObservedReply(MpStationReply reply)
        {
            if(_config==null||_client==null||reply==null||!reply.AudibleNow())return;
            if(!Overwatch.Speech.CasComponentLibrary.Current.ImportPlan(reply.Text,reply.Components)){
                _log?.LogWarning("Shared controller reply missing recorded components; playback held.");return;
            }
            // Playback only: never run another pilot's clearance/check-in through our director.
            _pipeline.Submit(reply.Role,reply.Type,reply.Voice,reply.Text,reply.Seconds,
                _clock+Mathf.Min(20f,ClipLifetimeSeconds(reply.Type)),_clock,reply.ObserverReceipt(),reply.Priority);
            _log?.LogInfo("MP controller reply heard: player="+reply.Origin+" role="+reply.Role+" station="+reply.Station);
        }

        internal bool SharedAudioPrepared(string voice,string text)=>_client!=null&&_client.IsPrepared(voice,text);
        internal bool PrepareSharedAudio(RadioRole role,RadioEventType type,string voice,string text,System.Action<ClipData> ready,System.Action<string> failed){
            if(_client==null)return false;var effect=_effect?.CaptureWorker(role,type);
            return _client.Request(voice,text,clip=>{try{ready(effect==null?clip:effect(clip));}catch(System.Exception e){failed(e.GetType().Name);}},failed,false);
        }
        internal void PlaySharedAudio(MpStationReply reply,ClipData audio,GroundSpeechReceipt receipt){
            if(_host==null||audio==null||receipt==null)return;
            PlayClip(new ReadyClip{Role=reply.Role,Type=reply.Type,Text=reply.Text,Priority=reply.Priority,DisplaySeconds=reply.Seconds,GroundReceipt=receipt,Audio=audio,EffectPrepared=true});
        }
        internal void EndSharedAudio(uint id,bool death,bool completed=true){
            for(int i=_activeSources.Count-1;i>=0;i--){var active=_activeSources[i];if(active.GroundReceipt?.SharedRadioId!=id)continue;if(death&&TryDeathCutoff(i))continue;_subtitles.End(active.CaptionId,_clock,!completed);active.Source?.Stop();}
        }
        internal void MuteSharedAudio(uint id){for(int i=_activeSources.Count-1;i>=0;i--)if(_activeSources[i].GroundReceipt?.SharedRadioId==id){StopAndDestroy(_activeSources[i]);_activeSources.RemoveAt(i);}}

        private static float ClipLifetimeSeconds(RadioEventType type)
        {
            switch (type)
            {
                case RadioEventType.NuclearMassLaunch:case RadioEventType.NuclearImpactLocations:return 45f;
                case RadioEventType.NavalBrace:return 3f;
                case RadioEventType.EasterEggLossBurst:return 12f;
                case RadioEventType.EasterEggFinalCall:return 8f;
                case RadioEventType.NavalSinking:return 30f;
                case RadioEventType.NavalDamage:return 12f;
                case RadioEventType.CounterBatteryControl:
                case RadioEventType.RequestedPicture:
                case RadioEventType.CasBriefing:
                case RadioEventType.CasSupportComplete:
                    return 45f;
                case RadioEventType.NewContact:
                case RadioEventType.GroundSupportLead:
                case RadioEventType.PictureUpdate:
                case RadioEventType.VectorToTarget:
                case RadioEventType.GroundSupportVector:
                    return ContactInfoLifetimeSeconds;
                case RadioEventType.BattlefieldChatter:
                case RadioEventType.FriendlyWeaponCall:
                case RadioEventType.FriendlyPilotEvent:
                    return BattlefieldChatterLifetimeSeconds;
                case RadioEventType.CounterBatteryOffer:
                case RadioEventType.GroundRoutineChatter:
                case RadioEventType.SupportCoordination:
                case RadioEventType.CasProgress:
                    return 20f;
                default:
                    return PendingSpeechSeconds;
            }
        }

        public void TransmitImmediate(RadioRole role, RadioEventType type, string text, float displaySeconds)
        {
            if (!RadioRoles.AllowsPlayerSpeech(_config, role, type)) return;
            StopAll();
            Transmit(role, type, text, displaySeconds);
        }

        public void StopTransmissions(RadioEventType type)
        {
            MultiplayerRadio.CancelScheduledType(type,_forceCancel);
            if(SupportExchangePlaybackGate.IsControllerLead(type)||type==RadioEventType.GroundSupportAcknowledged||type==RadioEventType.GroundSupportCompleted)_supportExchange.Cancel();
            _pipeline.PurgeType(type, _clock);

            for (int i = _activeSources.Count - 1; i >= 0; i--)
            {
                if (_activeSources[i].Type != type)
                    continue;
                if(_activeSources[i].GroundReceipt?.SharedRadioId>0)continue;
                if(!_forceCancel&&_activeSources[i].DeathBurst)continue;
                if(!_forceCancel&&TryDeathCutoff(i))continue;

                if (_activeSources[i].GroundReceipt?.FinishOnCancel==true || _activeSources[i].Role==RadioRole.Awacs&&type==RadioEventType.SupportCoordination || !_forceCancel && RadioSpeechPriority.FinishOnCancel(type)&&GroundSpeechPlayback.IsValid(_activeSources[i].GroundReceipt))
                { _log?.LogDebug("Letting current radio sentence finish: " + type); continue; }
                _log?.LogInfo("Radio playback interrupted ["+_activeSources[i].Role+"/"+type+"]: cancel type; forced="+_forceCancel+"; receiptValid="+GroundSpeechPlayback.IsValid(_activeSources[i].GroundReceipt)+"; "+_activeSources[i].Text);
                TowerIncidentPlayback.Cancelled(_activeSources[i].Type);NuclearBroadcastPlayback.Cancelled(_activeSources[i].Type,_activeSources[i].Text);
                StopAndDestroy(_activeSources[i]);
                _activeSources.RemoveAt(i);
            }
        }

        public bool HasAudioWork(RadioRole role)
        {
            return HasResponseWorkForRole(role);
        }

        public void ShowSubtitle(RadioRole role, string text, float displaySeconds)
        {
            if (_config == null || !_config.SubtitlesEnabled.Value || string.IsNullOrWhiteSpace(text))
                return;

            _subtitles.Message(role,text,_clock,displaySeconds);
        }

        public void ClearReadbackPrompt(TowerReadbackKind kind)
        {
            _subtitles.ClearReadbackPrompt(kind);
        }

        public void ShowAwacsCheckInPrompt(string awacsCallsign, string playerCallsign)
        {
            if (_config == null || !_config.SubtitlesEnabled.Value)
                return;

            if(!_config.VoiceCommandsEnabled.Value&&_config.QuickRadioEnabled.Value)_subtitles.ShowRadioInstruction("Tune Command. "+_config.QuickRadioOpen.Value+" radio menu > Check in.",_clock);
            else _subtitles.ShowAwacsCheckInPrompt(awacsCallsign, playerCallsign, _clock);
        }

        public void ShowClearancePrompt(string station,bool grounded){if(_config!=null&&_config.SubtitlesEnabled.Value)_subtitles.ShowRadioInstruction(!_config.VoiceCommandsEnabled.Value&&_config.QuickRadioEnabled.Value?"Tune Tower. "+_config.QuickRadioOpen.Value+" radio menu > Tower requests > Request callsign.":PlayerClearanceRequest.Prompt(station,grounded),_clock);}
        public void ClearAwacsCheckInPrompt()
        {
            _subtitles.ClearAwacsCheckInPrompt();
        }

        internal void CutTowerForLoss(){
            for(int i=_activeSources.Count-1;i>=0;i--)if(_activeSources[i].Role==RadioRole.Tower&&!TowerIncidentPlayback.IsIncident(_activeSources[i].Type)){StopAndDestroy(_activeSources[i]);_activeSources.RemoveAt(i);}
        }

        internal void CutTowerThreat(uint towerId)
        {
            for (int index = _activeSources.Count - 1; index >= 0; index--)
            {
                var active = _activeSources[index];
                if (active.Type != RadioEventType.TowerThreatReport || active.GroundReceipt?.SubjectId != towerId)
                    continue;
                _log?.LogInfo("Radio playback interrupted [Tower/TowerThreatReport]: tower struck; " + active.Text);
                TowerIncidentPlayback.Cancelled(active.Type);
                StopAndDestroy(active);
                _activeSources.RemoveAt(index);
            }
        }

        public void StopAll()
        {
            _supportExchange.Cancel();
            _pipeline.PurgeAll();
            _acknowledgements.Clear();

            for (int i = _activeSources.Count - 1; i >= 0; i--) {
                _log?.LogInfo("Radio playback interrupted ["+_activeSources[i].Role+"/"+_activeSources[i].Type+"]: stop all; "+_activeSources[i].Text);
                TowerIncidentPlayback.Cancelled(_activeSources[i].Type);NuclearBroadcastPlayback.Cancelled(_activeSources[i].Type,_activeSources[i].Text);
                StopAndDestroy(_activeSources[i]);
            }

            _activeSources.Clear();
            _subtitles.Clear();
            _nextChannelStart = 0;System.Array.Clear(_netNextStart,0,_netNextStart.Length);
        }

        public void StopAllExcept(RadioEventType type)
        {
            _forceCancel = true;
            try {
            foreach (RadioEventType candidate in System.Enum.GetValues(typeof(RadioEventType)))
            {
                if (candidate != type)
                    StopTransmissions(candidate);
            }

            _acknowledgements.Clear();
            } finally { _forceCancel = false; }
        }

        public void Tick()
        {
            if(_config!=null)CasComponentLibrary.Enabled=_config.RecordedCasBriefings.Value;
            _sidecar?.Tick();
            UpdateClock();
            bool missileAlerts = _config == null || _config.RadioMissileAlerts.Value;
            if (!missileAlerts && _missileAlertsEnabled) StopTransmissions(RadioEventType.MissileThreat);
            _missileAlertsEnabled = missileAlerts;
            _pipeline.Tick(_clock);
            Overwatch.Api.ApiHub.Completion.Advance(_paused?0:_clock-_apiClock);_apiClock=_clock;
            MultiplayerRadio.TickRadioTimeline();

            if (_host == null || _paused){RefreshRadioCaptions();return;}

            CleanupFinishedSources();
            for(int i=0;i<_activeSources.Count;i++)TryDeathCutoff(i);
            UpdateActiveVolumes();
            ProcessPendingAcknowledgement();

            int maxConcurrent = _config != null ? Mathf.Clamp(_config.MaxConcurrentTransmissions.Value, 1, 6) : 3;
            if(IndependentNets)maxConcurrent=4;
            else if (_config != null && _config.SingleRadioChannel.Value) maxConcurrent = 1;
            TryPlayEasterPriority(maxConcurrent);
            while (_activeSources.Count < maxConcurrent)
            {
                ReadyClip clip;
                if (!_pipeline.TryTakeReady(_clock, CanPlayNow, out clip, IndependentNets?(System.Func<ReadyClip,int>)ReceiveRank:null))
                    break;

                PlayClip(clip);
            }
            UpdateActiveVolumes();
            RefreshRadioCaptions();
        }

        private void RefreshRadioCaptions()
        {
            for(int i=0;i<_activeSources.Count;i++){
                var active=_activeSources[i];if(active.Source==null||active.Clip==null||active.DeathBurst)continue;
                if(active.CaptionId==0&&_config!=null&&_config.SubtitlesEnabled.Value){
                    string spokenText=active.CaptionText??active.Text;
                    string speaker=RadioCaptionIdentity.Speaker(active.Role,active.Type,spokenText,RadioRuntime.RecognitionSnapshot,active.GroundReceipt?.SubjectId??0,active.GroundReceipt?.SharedSpeaker,active.GroundReceipt?.SpeakerStation,_config.EffectivePlayerCallsign);
                    active.CaptionId=_subtitles.Begin(active.Role,active.Type,spokenText,speaker,_clock,active.Clip.samples/(float)active.Clip.frequency,active.Priority,active.RequiresSpokenReadback,active.ReadbackKind,active.Source.timeSamples/(float)active.Clip.frequency);_activeSources[i]=active;
                }
                _subtitles.Progress(active.CaptionId,active.Source.timeSamples/(float)active.Clip.frequency);
            }
            _subtitles.Tick(_clock);
        }

        private bool SharesIntroLane(ActiveTransmission active,ReadyClip intro)
        {
            if(IndependentNets)return RadioNetPolicy.For(active.Role,active.Type)==RadioNet.Command
                ||RadioSpeakerPolicy.Same(intro.Role,intro.GroundReceipt?.SubjectId??0,active.Role,active.GroundReceipt?.SubjectId??0);
            return _config.SingleRadioChannel.Value||active.Role==intro.Role;
        }

        private bool CanCutForIntro(ActiveTransmission active)=>!active.DeathBurst&&!active.RequiresSpokenReadback
            &&!(active.GroundReceipt?.SharedRadioId>0)&&EasterConversation.IntroCanInterrupt(active.Role,active.Type,active.Priority);

        private void TryPlayEasterPriority(int maxConcurrent)
        {
            if(_config==null||_activeSources.Count==0||MultiplayerRadio.Voice.Speaking(RadioNet.Command))return;
            if(!_pipeline.TryTakeReady(_clock,clip=>{
                if(!EasterConversation.PreemptsRoutine(clip.Type)||!RadioNetPanel.CanReceive(clip.Role,clip.Type,clip.Priority))return false;
                int interruptible=0;
                foreach(var active in _activeSources){
                    if(!SharesIntroLane(active,clip))continue;
                    if(!CanCutForIntro(active))return false;
                    interruptible++;
                }
                return interruptible>0&&_activeSources.Count-interruptible<maxConcurrent;
            },out var intro))return;
            for(int i=_activeSources.Count-1;i>=0;i--){
                var active=_activeSources[i];
                if(!SharesIntroLane(active,intro))continue;
                StopAndDestroy(active);
                _activeSources.RemoveAt(i);
                _log?.LogInfo("Radio playback interrupted ["+active.Role+"/"+active.Type+"]: "+intro.Type+".");
            }
            PlayClip(intro);
        }

        private int ReceiveRank(ReadyClip clip)=>RadioReceiveMix.Rank(RadioNetPanel.Selected,clip.Role,clip.Type,clip.Priority);
        private bool CanPlayNow(ReadyClip clip)
        {
            if(!RadioNetPanel.CanReceive(clip.Role,clip.Type,clip.Priority))return false;
            if(EasterConversation.PreemptsRoutine(clip.Type)&&MultiplayerRadio.Voice.Speaking(RadioNet.Command))return false;
            foreach(var speaking in _activeSources)
                if(speaking.Source!=null&&RadioSpeakerPolicy.Same(clip.Role,clip.GroundReceipt?.SubjectId??0,speaking.Role,speaking.GroundReceipt?.SubjectId??0))return false;
            if(clip.GroundReceipt?.Observer!=true&&(!IndependentNets||RadioNetPolicy.For(clip.Role,clip.Type)==RadioNet.Command||clip.Type==RadioEventType.GroundSupportAcknowledged||clip.Type==RadioEventType.GroundSupportCompleted)&&!_supportExchange.CanPlay(clip.Type,clip.Priority,_clock))return false;
            if(clip.GroundReceipt?.Observer!=true&&clip.Type==RadioEventType.GroundSupportAcknowledged&&!_supportExchange.CanAcknowledge(_clock))return false;
            if(IndependentNets){
                var net=RadioNetPolicy.For(clip.Role,clip.Type);
                if(MultiplayerRadio.Voice.Speaking(net))return false;
                int occupied=0;foreach(var active in _activeSources)if(active.Source!=null)occupied|=1<<(int)RadioNetPolicy.For(active.Role,active.Type);
                if(!RadioReceiveMix.CanStart(net,occupied,_clock,_netNextStart[(int)net]))return false;
            }
            if (!RadioChannelPolicy.CanStart(!IndependentNets && _config != null && _config.SingleRadioChannel.Value,
                _activeSources.Count, _clock, _nextChannelStart)) return false;
            // Ground hails may reach the ready queue long after their director dispatch
            // because TTS is asynchronous. Enforce the interval here so the calls the player
            // hears remain separated even after a slow sidecar start or an audio backlog.
            if (clip.Type == RadioEventType.GroundSupportHail &&
                !_groundSupportPlaybackGate.CanStart(_clock))
            {
                return false;
            }

            return IndependentNets||!IsRoleActive(clip.Role);
        }

        private void ShowSubtitleFallback(RadioRole role, string text, float displaySeconds)
        {
            Overwatch.Api.ApiHub.Completion.Dropped(text); // speech synthesis failed: caption only
            if (_config != null && _config.SubtitlesEnabled.Value)
                _subtitles.Message(role,text,_clock,displaySeconds,true);
        }

        /// <summary>Radio time only advances while the game is unpaused. Paused sources report
        /// isPlaying=false, so cleanup/expiry/acknowledgement logic must freeze with them or the
        /// whole backlog silently drains during a pause.</summary>
        private float _apiClock;
        private void UpdateClock()
        {
            int frame=Time.frameCount;
            if(frame==_lastClockFrame)return;
            _lastClockFrame=frame;
            bool frozen=AudioListener.pause||Time.timeScale<=.0001f;
            _paused=frozen;
            _clock+=frozen?0:Time.unscaledDeltaTime;
        }

        internal static bool StaleOwnGoAround(ReadyClip clip,Snapshot world)=>clip.Type==RadioEventType.TowerGoAround&&clip.GroundReceipt?.Observer!=true&&world!=null&&world.Player.Valid&&world.Player.Grounded;
        private float[] PlaybackSamples(ReadyClip packet)
        {
            var raw = packet.Audio.Samples;
            if (packet.EffectPrepared || _effect == null) return raw;
            try { return _effect.ProcessLegacy(raw, packet.Audio.SampleRate); }
            catch (System.Exception failure)
            {
                _log?.LogWarning("Recording filter unavailable; using unprocessed samples: " + failure.GetType().Name);
                return raw;
            }
        }

        private void PlayClip(ReadyClip clip)
        {
            if(!GroundSpeechPlayback.IsValid(clip.GroundReceipt))return;
            if(RadioNetPanel.Active&&RadioNetPolicy.For(clip.Role,clip.Type)==RadioNet.Tower&&!string.IsNullOrEmpty(clip.GroundReceipt?.SpeakerStation)&&!TowerControlWorld.CanHear(clip.GroundReceipt.SpeakerStation,clip.Type))return;
            if(StaleOwnGoAround(clip,RadioRuntime.RecognitionSnapshot)){_log?.LogInfo("Discarded own queued go-around after touchdown.");return;}
            if(clip.Role==RadioRole.Tower&&!TowerIncidentPlayback.IsIncident(clip.Type)&&NativeTowerIncidents.LocalOffline)return;
            if (clip.Audio == null || clip.Audio.Samples == null || clip.Audio.Samples.Length == 0 || _host == null)
                return;

            // Purge once more at playback time in case unrelated radio traffic completed while
            // this clip was waiting for TTS or for its audio lane.
            if (clip.GroundReceipt?.Observer!=true&&PlayerResponsePolicy.CancelsOutstandingAutomaticAcknowledgements(clip.Type, clip.Text))
                CancelOutstandingAutomaticAcknowledgements();

            float[] samples = PlaybackSamples(clip);

            if (samples == null || samples.Length == 0)
                return;

            AudioClip audioClip = AudioClip.Create("OverwatchTTS", samples.Length, 1, clip.Audio.SampleRate, false);
            AudioSource source = null;
            int receiveToken=0;GameObject receptionHost=null;ReceptionFilter receptionFilter=null;
            try
            {
                audioClip.SetData(samples, 0);

                if(_config.RadioReceptionEnabled.Value&&ReceptionPolicy.Filter(clip.Role,clip.Type)){
                    receptionHost=new GameObject("Overwatch RX "+RadioNetPolicy.For(clip.Role,clip.Type));receptionHost.transform.SetParent(_host.transform,false);source=receptionHost.AddComponent<AudioSource>();receptionFilter=receptionHost.AddComponent<ReceptionFilter>();receptionFilter.Configure(RadioReceptionWorld.Quality(RadioNetPolicy.For(clip.Role,clip.Type)),_config.RadioReceptionStrength.Value,_config.RadioCharacter.Value,_config.RadioDistortion.Value,_config.OverlordRadioStrength.Value);
                }else source = _host.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.spatialBlend = 0f;
                source.ignoreListenerPause = clip.GroundReceipt?.SharedRadioId>0;
                source.volume = VolumeForRole(clip.Role)*RadioReceiveMix.WithPlayerPriority(IndependentNets?RadioReceiveMix.Gain(RadioNetPanel.Selected,clip.Role,clip.Type,_activeSources.Exists(a=>a.Source!=null&&RadioReceiveMix.IsForeground(RadioNetPanel.Selected,a.Role,a.Type,a.Source.isPlaying))):1f,MultiplayerRadio.Voice.AnySpeaking);
                source.clip = audioClip;
                if(clip.GroundReceipt?.SharedRadioId>0&&clip.GroundReceipt.SharedSeekSeconds>0)source.timeSamples=System.Math.Min(samples.Length-1,(int)(clip.GroundReceipt.SharedSeekSeconds*clip.Audio.SampleRate));
                source.Play();
                if(!RadioRoles.IsPlayerRole(clip.Role))receiveToken=clip.GroundReceipt?.SharedSpeaker!=null?RadioNetPanel.BeginReceiving(RadioNetPolicy.For(clip.Role,clip.Type),clip.GroundReceipt.SharedSpeaker,Time.time,samples.Length/(float)clip.Audio.SampleRate):RadioNetPanel.Receiving(clip.Role,clip.Type,clip.Priority,samples.Length/(float)clip.Audio.SampleRate,clip.Text,clip.GroundReceipt?.SubjectId??0);
                RadioNetPanel.SetReceiveLevel(receiveToken,ReceiveLevel(source));
            }
            catch
            {
                // The clip is only tracked once it reaches _activeSources; destroy it here or it
                // survives as an orphaned asset-type object.
                if (source != null)
                    Object.Destroy(source);
                if(receptionHost!=null)Object.Destroy(receptionHost);
                Object.Destroy(audioClip);
                throw;
            }
            if (!clip.HoldingResponse && clip.Type == RadioEventType.GroundSupportHail)
                _groundSupportPlaybackGate.MarkStarted(_clock);
            if(clip.GroundReceipt?.Observer!=true&&!clip.HoldingResponse&&SupportExchangePlaybackGate.IsControllerLead(clip.Type))_supportExchange.Started(clip.Text);
            TowerIncidentPlayback.Started(clip.Type);NuclearBroadcastPlayback.Started(clip.Type,clip.Text);
            _log?.LogInfo($"Radio playback started [{clip.Role}/{clip.Type}] utc={System.DateTime.UtcNow:o} clock={_clock} why={RadioNetPanel.Why(clip.Role,clip.Type,clip.Priority)}: {clip.Text}");
            if(clip.Type>=RadioEventType.ExternalCommand)Overwatch.Api.ApiHub.Completion.Started(clip.Text);
            TowerReadbackExpectation readbackExpectation;
            bool requiresSpokenReadback = TryGetSpokenTowerReadback(clip, out readbackExpectation);
            string captionText=clip.CaptionText??clip.Text;
            string captionSpeaker=RadioCaptionIdentity.Speaker(clip.Role,clip.Type,captionText,RadioRuntime.RecognitionSnapshot,clip.GroundReceipt?.SubjectId??0,clip.GroundReceipt?.SharedSpeaker,clip.GroundReceipt?.SpeakerStation,_config?.EffectivePlayerCallsign??"Falcon 1-1");
            int captionId=_config!=null&&_config.SubtitlesEnabled.Value?_subtitles.Begin(clip.Role,clip.Type,captionText,captionSpeaker,_clock,samples.Length/(float)clip.Audio.SampleRate,clip.Priority,requiresSpokenReadback,readbackExpectation.Kind,source.timeSamples/(float)clip.Audio.SampleRate):0;
            _activeSources.Add(new ActiveTransmission
            {
                Role = clip.Role,
                Type = clip.Type,
                ReceiveToken=receiveToken, CaptionId=captionId, Priority=clip.Priority,
                Source = source,ReceptionHost=receptionHost,Reception=receptionFilter,
                Clip = audioClip,
                Text = clip.Text,
                CaptionText = captionText,
                Station = clip.GroundReceipt?.SpeakerStation ?? (clip.Role == RadioRole.Tower ? RadioNetPanel.TowerStation : _config.AwacsCallsign.Value),
                GroundReceipt=clip.GroundReceipt,
                Response = ResponseFor(clip),
                RequiresSpokenReadback = requiresSpokenReadback,ReadbackKind=readbackExpectation.Kind
                ,HoldingResponse=clip.HoldingResponse
            });


            if (!_playbackLogged)
            {
                _playbackLogged = true;
                _log?.LogInfo($"Overwatch voice playback started: {samples.Length} samples @ {clip.Audio.SampleRate} Hz, effect={_config != null && _config.RadioEffectEnabled.Value}");
            }
        }

        private void CleanupFinishedSources()
        {
            var replies=new List<PlayerResponse>();
            for(int position=_activeSources.Count-1;position>=0;--position)
            {
                var finished=_activeSources[position];
                bool invalidObserver=finished.GroundReceipt?.Observer==true&&finished.GroundReceipt.SharedRadioId==0&&!GroundSpeechPlayback.IsValid(finished.GroundReceipt);
                if(!invalidObserver&&finished.Source!=null&&finished.Source.isPlaying)continue;
                _activeSources.RemoveAt(position);
                if(invalidObserver){StopAndDestroy(finished);continue;}
                if(finished.Source!=null)
                {
                    CompletePlayback(finished);
                    if((finished.GroundReceipt?.SharedRadioId ?? 0) == 0 && !string.IsNullOrEmpty(finished.Response.Text))replies.Add(finished.Response);
                }
                StopAndDestroy(finished,false);
            }
            replies.Reverse();foreach(var reply in replies)QueueAcknowledgement(reply);
        }

        void CompletePlayback(ActiveTransmission finished)
        {
            bool own=finished.GroundReceipt?.Observer!=true;
            bool local=(finished.GroundReceipt?.SharedRadioId??0)==0;
            bool committed=own&&!finished.HoldingResponse&&GroundSpeechPlayback.IsValid(finished.GroundReceipt);
            if(committed&&local)SpeechHeard?.Invoke(finished.Role,finished.Type,finished.CaptionText??finished.Text,finished.Station);
            GroundSpeechPlayback.Finished(finished.GroundReceipt);
            TowerIncidentPlayback.Finished(finished.Type);NuclearBroadcastPlayback.Finished(finished.Type,finished.Text);
            if(committed&&local)
            {
                if(SupportExchangePlaybackGate.IsControllerLead(finished.Type))_supportExchange.Finished(finished.Text,_clock);
                if(finished.Type==RadioEventType.GroundSupportAcknowledged||finished.Type==RadioEventType.GroundSupportCompleted)_supportExchange.Acknowledged(finished.Text);
            }
            float gap=_clock+Mathf.Clamp(_config.RadioCallGap.Value,0,2);
            if(IndependentNets)_netNextStart[(int)RadioNetPolicy.For(finished.Role,finished.Type)]=gap;
            if(_config.SingleRadioChannel.Value)_nextChannelStart=gap;
            if(committed&&local&&finished.RequiresSpokenReadback)RadioEventBus.Enqueue(new RadioEvent{Type=RadioEventType.TowerReadbackRequired,Text=finished.Text});
            _log?.LogInfo("Playback finished: "+finished.Role+" / "+finished.Type);
        }

        private void UpdateActiveVolumes()
        {
            bool foreground=MultiplayerRadio.Voice.Foreground;int best=-1,rank=int.MinValue;
            for(int i=0;i<_activeSources.Count;i++){var a=_activeSources[i];if(a.Source==null||!a.Source.isPlaying)continue;if(RadioReceiveMix.IsForeground(RadioNetPanel.Selected,a.Role,a.Type,true))foreground=true;int score=RadioReceiveMix.Rank(RadioNetPanel.Selected,a.Role,a.Type,0);if(score>rank){best=i;rank=score;}}
            for (int i = 0; i < _activeSources.Count; i++)
            {
                var a=_activeSources[i];AudioSource source = a.Source;if(a.Reception!=null)a.Reception.Set(_config.RadioReceptionEnabled.Value?RadioReceptionWorld.Quality(RadioNetPolicy.For(a.Role,a.Type)):1,_config.RadioReceptionStrength.Value);
                if (source != null){float target=VolumeForRole(a.Role)*RadioReceiveMix.WithPlayerPriority(IndependentNets?RadioReceiveMix.Gain(RadioNetPanel.Selected,a.Role,a.Type,foreground):1f,MultiplayerRadio.Voice.AnySpeaking);source.volume=Mathf.MoveTowards(source.volume,target,Time.unscaledDeltaTime*5f);RadioNetPanel.SetReceiveLevel(a.ReceiveToken,ReceiveLevel(source));}
            }
            if(IndependentNets&&best>=0){var a=_activeSources[best];RadioNetPanel.FocusReceiving(a.ReceiveToken,a.Role,a.Type,a.Text,Mathf.Max(.1f,a.Clip.length-a.Source.time));}
        }

        internal bool HasSelectedNetAudio(){foreach(var a in _activeSources)if(a.Source!=null&&a.Source.isPlaying&&RadioNetPolicy.For(a.Role,a.Type)==RadioNetPanel.Selected)return true;return false;}
        private float ReceiveLevel(AudioSource source){float master=_config!=null?_config.Volume.Value:.8f;return source==null||master<=0?0:Mathf.Clamp01(source.volume/master);}
        private float VolumeForRole(RadioRole role)
        {
            if (_config == null) return .8f;
            float receiveScale = _pushToTalkActive && !IsPlayerRole(role) ? Mathf.Clamp01(_config.PushToTalkReceiveVolume.Value) : 1;
            return receiveScale * _config.Volume.Value;
        }

        private bool IsRoleActive(RadioRole role) => _activeSources.Exists(active=>active.Source!=null&&SameAudioLane(role,active.Role));

        private string VoiceForRole(RadioRole role)
        {
            if(role==RadioRole.Awacs&&_config.OverlordVoiceEnabled.Value)return RecordedAudioProvider.OverlordVoiceId;
            string actor=role==RadioRole.Tower?_config.TowerVoice.Value:IsPlayerRole(role)?_config.PlayerVoice.Value:role==RadioRole.Game?_config.WingmanVoice.Value:_config.AwacsVoice.Value;
            if(RecordedAudioProvider.IsLocalVoice(actor))return actor;
            return RecordedRadioLibrary.Current.HasVoice(actor)?RecordedAudioProvider.PoolPrefix+actor:actor;
        }

        private void QueueAcknowledgement(PlayerResponse acknowledgement)
        {
            if (_config?.PlayerAcknowledgements.Value != true) return;
            _acknowledgements.TryEnqueue(acknowledgement, _clock, HasResponseWorkForRole(acknowledgement.Role));
        }

        private void ProcessPendingAcknowledgement()
        {
            if (HasNonPlayerAudioWork()) { _acknowledgements.Defer(_clock); return; }
            if (_acknowledgements.TryDequeue(_clock, out var response) && !string.IsNullOrWhiteSpace(response.Text))
                Transmit(response.Role, RadioEventType.PlayerAcknowledgement, response.Text, 2);
        }

        private bool HasNonPlayerAudioWork() => _pipeline.HasNonPlayerWork()||_activeSources.Exists(active=>active.Source!=null&&!IsPlayerRole(active.Role));

        private bool HasResponseWorkForRole(RadioRole role) =>
            _pipeline.HasWorkForRole(role) || _acknowledgements.HasForRole(role) ||
            _activeSources.Exists(item => item.Source != null && item.Role == role);

        private PlayerResponse ResponseFor(ReadyClip clip)
        {
            if (clip.HoldingResponse||clip.GroundReceipt?.Observer==true) return default;
            if (_config == null || !_config.PlayerAcknowledgements.Value)
                return default;

            return _responsePolicy.ResponseFor(clip.Role, clip.Type, clip.Text, SpokenTowerReadbacksEnabled());
        }

        private void CancelOutstandingAutomaticAcknowledgements()
        {
            _acknowledgements.Clear();
            for (int remaining = _activeSources.Count; remaining != 0;)
            {
                int index = --remaining;
                var transmission = _activeSources[index];
                if (transmission.Response.Text == null) continue;
                transmission.Response = new PlayerResponse();
                _activeSources[index] = transmission;
            }
        }

        private bool TryGetSpokenTowerReadback(ReadyClip clip, out TowerReadbackExpectation expectation)
        {
            expectation = default;
            if (clip.HoldingResponse||clip.GroundReceipt?.Observer==true) return false;
            if (clip.Role != RadioRole.Tower || !SpokenTowerReadbacksEnabled())
                return false;

            return TowerReadbackMatcher.TryCreate(clip.Text, out expectation);
        }

        private bool SpokenTowerReadbacksEnabled()
        {
            return _config != null &&
                   _config.RadioCommandsAvailable &&
                   _config.VoiceRequireTowerReadbacks.Value;
        }

        internal void Suspend() { StopAll(); _sidecar?.Suspend(); }

        public void Shutdown()
        {
            _sidecar?.ShutdownAndWait(2500);
            _sidecar = null;
            _client = null;
            _pipeline.Detach();

            StopAll();
            _subtitles.Shutdown();
            SyntheticVoice.Shutdown();
        }

        internal string ServiceStatusLine => "Recognition: "+ServiceHealthPolicy.Label(_config!=null&&!_config.VoiceCommandsEnabled.Value?RadioServiceState.Disabled:_sidecar?.RecognitionState??RadioServiceState.Starting);

        public void DrawGui()
        {
            if (_config == null)
                return;

            if (_config.SidecarStatusDisplay.Value)
                _statusHud.Draw(_sidecar, _config, _clock);

            if (_config.SubtitlesEnabled.Value)
                _subtitles.Draw(_clock);
        }

        private static bool SameAudioLane(RadioRole a, RadioRole b)
        {
            if (IsPlayerRole(a) && IsPlayerRole(b))
                return true;

            return a == b;
        }

        private static bool IsPlayerRole(RadioRole role)
        {
            return RadioRoles.IsPlayerRole(role);
        }

        private bool TryDeathCutoff(int index)
        {
            var active=_activeSources[index];
            if(active.DeathBurst||active.Source==null||!active.Source.isPlaying||active.GroundReceipt?.ConfirmedDestroyed==null||!active.GroundReceipt.ConfirmedDestroyed())return false;
            if(!GroundSpeechPlayback.ShouldUseDeathBurst(active.GroundReceipt)){
                if(active.GroundReceipt.FinishOnCancel)return false;
                _subtitles.Interrupt(active.CaptionId,_clock);active.Source.Stop();RadioNetPanel.EndReceiving(active.ReceiveToken);active.DeathBurst=true;active.GroundReceipt=null;active.Response=default;active.RequiresSpokenReadback=false;_activeSources[index]=active;
                _log?.LogInfo("Radio playback ended ["+active.Role+"/"+active.Type+"]: confirmed loss; no inline explosion; "+active.Text);return true;
            }
            var old=active.Clip;int rate=old.frequency;
            var original=new float[old.samples];old.GetData(original,0);int at=System.Math.Min(original.Length,active.Source.timeSamples);
            var tail=new float[System.Math.Min(original.Length-at,(int)(rate*.12))];System.Array.Copy(original,at,tail,0,tail.Length);
            var samples=TerminalRadioBurst.Build(tail,rate,_effect.CaptureTerminalWorker());
            var burst=AudioClip.Create("Overwatch terminal blast",samples.Length,1,rate,false);burst.SetData(samples,0);
            _subtitles.Interrupt(active.CaptionId,_clock);active.Source.Stop();active.Source.clip=burst;active.Source.Play();Object.Destroy(old);
            RadioNetPanel.EndReceiving(active.ReceiveToken);active.ReceiveToken=RadioNetPanel.Receiving(active.Role,active.Type,3,samples.Length/(float)rate,active.Text,active.GroundReceipt?.SubjectId??0);
            active.Clip=burst;active.DeathBurst=true;active.GroundReceipt=null;active.Response=default;active.RequiresSpokenReadback=false;_activeSources[index]=active;
            _log?.LogInfo("Radio playback interrupted ["+active.Role+"/"+active.Type+"]: confirmed group destruction; explosion then cutoff; "+active.Text);return true;
        }
        private void StopAndDestroy(ActiveTransmission active,bool interrupted=true)
        {
            if(active.Type>=RadioEventType.ExternalCommand)Overwatch.Api.ApiHub.Completion.Ended(active.Text,!interrupted);
            _subtitles.End(active.CaptionId,_clock,interrupted);
            RadioNetPanel.EndReceiving(active.ReceiveToken);
            AudioSource source = active.Source;
            if (source != null)
            {
                source.Stop();
                source.clip = null;
                if(active.ReceptionHost==null)Object.Destroy(source);
            }

            if(active.ReceptionHost!=null)Object.Destroy(active.ReceptionHost);
            if (active.Clip != null)
                Object.Destroy(active.Clip);
        }

        private struct ActiveTransmission
        {
            public GameObject ReceptionHost;public ReceptionFilter Reception;
            public int ReceiveToken,CaptionId,Priority;
            public RadioRole Role;
            public RadioEventType Type;
            public AudioSource Source;
            // Kept alongside Source: AudioClips are asset-type objects that outlive a destroyed
            // host GameObject, so destruction must not depend on reaching them via source.clip.
            public AudioClip Clip;
            public string Text;
            public string CaptionText;
            public string Station;
            public PlayerResponse Response;
            public bool RequiresSpokenReadback;
            public TowerReadbackKind ReadbackKind;
            public bool HoldingResponse;
            public bool DeathBurst;
            public GroundSpeechReceipt GroundReceipt;
        }
    }
}

