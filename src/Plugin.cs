using System.IO;

using BepInEx;

using BepInEx.Configuration;

using BepInEx.Logging;

using HarmonyLib;

using Overwatch.Audio;

using Overwatch.Comms;

using Overwatch.Game;

using Overwatch.Speech;

using UnityEngine;



namespace Overwatch

{

    [BepInPlugin(Guid, Name, Version)]

    [BepInIncompatibility(LegacyGuid)]

    public class Plugin : BaseUnityPlugin

    {

        public const string Guid = "com.tommad.overwatch";

        private const string LegacyGuid = "com.lnenad.radiochatter";

        public const string Name = "Overwatch | Dynamic Radio Network";

        public const string Version = "1.1.1";

        internal const string DisplayVersion = "1.11";



        internal static ManualLogSource Log;

        internal static Config Cfg;

        // Hot reload (hot-reload-contract.md): the loader calls HotSave on the old copy, then HotLoad on the new copy after its Awake.
        internal static Plugin Instance;
        private static string _pendingHot;
        private CommsDirector _director;
        private bool _destroyed;

        /// <summary>Hot reload: JSON of what this copy hands over (area missions, mission task, recent calls). Null when there is nothing.</summary>
        public static string HotSave()
        {
            try { return Instance?._director?.HotSave(); }
            catch (System.Exception e) { Log?.LogWarning("[overwatch] hot save failed: " + e.GetType().Name + ": " + e.Message); return null; }
        }

        /// <summary>Hot reload: state from the previous copy. Applied when the first mission poll shows the same mission.</summary>
        public static void HotLoad(string state)
        {
            _pendingHot = state;
            try { if (Instance?._director != null) { Instance._director.HotLoad(state); _pendingHot = null; } }
            catch (System.Exception e) { Log?.LogWarning("[overwatch] hot load failed: " + e.GetType().Name + ": " + e.Message); }
        }



        private RadioSessionLog _sessionLog;

        private Harmony _harmony;

        private StatePoller _poller;

        private RadioAudioPlayer _output;

        private VoiceCommandController _voice;

        private bool _firstFrame;

        private string _startupFailure;

        private ContentSetup _setup;private bool _runtimeReady;

        private readonly FirstRunWelcome _welcome = new FirstRunWelcome();



        private void Awake()

        {

            Log = Logger;
            Instance = this;

            try{_sessionLog=new RadioSessionLog(System.IO.Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),"OVERWATCH","Diagnostics"));BepInEx.Logging.Logger.Listeners.Add(_sessionLog);}catch(System.Exception e){Log.LogWarning("Session diagnostics unavailable: "+e.GetType().Name);}

            ImportLegacySettings();

            Cfg = new Config(base.Config);



            _setup=new ContentSetup(Cfg,Log);

            if(_setup.Ready)StartRadio();

        }



        private void ImportLegacySettings()

        {

            string destination = base.Config.ConfigFilePath;

            string legacy = Path.Combine(Paths.ConfigPath, LegacyGuid + ".cfg");

            if (File.Exists(destination) || !File.Exists(legacy))

                return;



            try

            {

                File.Copy(legacy, destination, overwrite: false);

                base.Config.Reload();

                Log.LogInfo("Migrated saved OVERWATCH settings from the legacy plugin ID.");

            }

            catch (IOException error)

            {

                Log.LogWarning("Could not migrate saved OVERWATCH settings: " + error.Message);

            }

            catch (System.UnauthorizedAccessException error)

            {

                Log.LogWarning("Could not read saved OVERWATCH settings: " + error.Message);

            }

        }



        private void StartRadio()

        {

            if (_runtimeReady || _startupFailure != null) return;

            try { StartRadioCore(); }

            catch (System.Exception error)

            {

                _startupFailure = error.GetType().Name + ": " + error.Message;

                Log.LogError("OVERWATCH startup failed; rolling back owned integration: " + error);

                try { _voice?.Shutdown(); RadioRuntime.Shutdown(); _output?.Shutdown(); } catch (System.Exception cleanup) { Log.LogWarning(cleanup.GetType().Name); }

                try { _harmony?.UnpatchSelf(); } catch (System.Exception cleanup) { Log.LogWarning(cleanup.GetType().Name); }

                try { NvidiaSpeechAddon.Current?.Dispose(); } catch (System.Exception cleanup) { Log.LogWarning(cleanup.GetType().Name); }

                try { SyntheticVoice.Shutdown(); HotCleanup.Sweep(typeof(Plugin).Assembly, gameObject); } catch (System.Exception cleanup) { Log.LogWarning(cleanup.GetType().Name); }
                _harmony = null; _voice = null; _output = null; _poller = null; _director = null; _runtimeReady = false;

            }

        }



        private void StartRadioCore()

        {

            NvidiaSpeechAddon.Initialize(Cfg, _setup.IsManaged, _setup.VerifiedNvidiaPath);

            _harmony = new Harmony(Guid);

            _harmony.PatchAll(typeof(KillDisplayPatch).Assembly);

            var settingsHooks=Harmony.GetPatchInfo(AccessTools.Method(typeof(SettingsMenu),"OpenMenu"));

            Log.LogInfo("Native settings integration: "+(settingsHooks?.Postfixes.Count??0)+" category hooks installed.");



            _output = new RadioAudioPlayer();

            _output.Initialize(Cfg, gameObject, Log);



            CommsDirector director = _director = new CommsDirector(Cfg, _output, Log);
            if (_pendingHot != null) { director.HotLoad(_pendingHot); _pendingHot = null; }

            MultiplayerRadio.Initialize(Cfg,_output,director,gameObject,Log);

            _poller = new StatePoller();

            var adapter = new GameAdapter();

            adapter.ReportCompatibility(Log);

            _poller.Initialize(adapter, director, Cfg, Log);

            _voice = new VoiceCommandController(Cfg, Log, _output.Recognition);

            RadioRuntime.Initialize(_poller, _output, _voice, Cfg, Log);



            // Mid-mission start: pick up what the game only hands out when a mission loads.
            ObjectiveMarkerTemplatePatch.AttachLive();
            WeaponPatchHelpers.CacheHud(Object.FindFirstObjectByType<FlightHud>());

            _runtimeReady=true;

            int patches=0;foreach(var m in _harmony.GetPatchedMethods())patches++;
            Log.LogInfo($"[overwatch] hot load build {typeof(Plugin).Assembly.GetName().Name}, patches {patches}");
            Log.LogInfo($"{Name} {Version} loaded");

            Log.LogInfo($"Config: Enabled={Cfg.Enabled.Value}, SubtitlesEnabled={Cfg.SubtitlesEnabled.Value}");

        }



        private void Update()

        {

            if(!_firstFrame){_firstFrame=true;Log.LogInfo("OVERWATCH menu lifecycle ready; first frame.");}

            if (_startupFailure != null) return;

            if(!_runtimeReady){_setup?.Tick();if(_setup!=null&&_setup.Ready)StartRadio();return;}

            RadioRuntime.Tick();

            NvidiaSpeechAddon.Current?.Tick();

            _welcome.Tick(Cfg,RadioRuntime.RecognitionSnapshot);

        }



        private void OnGUI()

        {

            if (_startupFailure != null)

            {

                GUI.Box(new Rect(24, 24, System.Math.Min(900, Screen.width - 48), 130),

                    "OVERWATCH could not start. Owned hooks were removed.\n" + _startupFailure +

                    "\nCheck the game/mod versions and the session log, then restart the game.");

                return;

            }

            if(!_runtimeReady){_setup?.Draw();return;}

            _output?.DrawGui();

            _voice?.DrawGui();

            GroundSupportHud.Draw();

            CounterBatteryHud.Draw();

            RadioNetPanel.Draw();

        }



        private void OnDestroy()

        {

            if (_destroyed) return;
            _destroyed = true;
            Log?.LogInfo("[overwatch] hot unload");
            Log?.LogInfo("OVERWATCH plugin stopped; removing owned hooks.");

            if (_harmony != null)

            {

                _harmony.UnpatchSelf();

                _harmony = null;

            }



            _welcome.Dispose();

            NvidiaSpeechAddon.Current?.Dispose();

            _setup?.Dispose();

            // Order matters: stop processes and tracked UI first (RadioRuntime.Shutdown also stops the speech worker and waits for it
            // to exit), then the PocketTTS helper, then sweep any Unity object that is still ours.
            if(_runtimeReady)RadioRuntime.Shutdown();
            try { SyntheticVoice.Shutdown(); } catch (System.Exception e) { Log?.LogWarning("[overwatch] synthetic voice stop: " + e.GetType().Name); }
            try { Overwatch.Api.ApiHub.Available = false; } catch { }
            int swept = HotCleanup.Sweep(typeof(Plugin).Assembly, gameObject);
            if (swept > 0) Log?.LogInfo("[overwatch] hot cleanup removed " + swept + " leftover objects");
            _runtimeReady = false; _director = null; _pendingHot = null;
            if (Instance == this) Instance = null;

            if(_sessionLog!=null){BepInEx.Logging.Logger.Listeners.Remove(_sessionLog);_sessionLog.Dispose();_sessionLog=null;}

        }

    }



    /// <summary>Typed wrapper over all BepInEx config entries (Â§10 of the plan).</summary>

    internal sealed class Config

    {

        private readonly ConfigFile _file;

        internal void Save()=>_file.Save();

        public readonly ConfigEntry<float> MonitoredRadioLevel,EasterEggChancePercent,EasterEggTalkIntervalSeconds;

        public readonly ConfigEntry<bool> EasterEggsEnabled,LawnmowerEnabled,DominicanPapiEnabled,SoloEnabled,EasterEggMusic,LawnmowerMusic;

        public readonly ConfigEntry<bool> ReducedRadioCongestion;

        public readonly ConfigEntry<bool> HeadsetRadioEnabled,QuickRadioEnabled;

        internal bool RadioCommandsAvailable=>VoiceCommandsEnabled.Value||QuickRadioEnabled.Value;

        public readonly ConfigEntry<float> HeadsetRadioScale,HeadsetRadioDistance;

        public readonly ConfigEntry<KeyboardShortcut> QuickRadioOpen,QuickRadioPrevious,QuickRadioNext,QuickRadioUp,QuickRadioDown,QuickRadioConfirm,QuickRadioCancel;

        // General

        public readonly ConfigEntry<string> ContentDirectory;

        internal readonly ConfigEntry<bool> FirstRunWelcomeSeen;

        internal readonly ConfigEntry<bool> NvidiaSpeechEnabled;

        public readonly ConfigEntry<bool> MultiplayerClientRadio;

        public readonly ConfigEntry<bool> MultiplayerSync,MultiplayerVoice;

        public readonly ConfigEntry<bool> Enabled;

        public readonly ConfigEntry<string> PlayerCallsign;

        public string EffectivePlayerCallsign=>Comms.PlayerRadioIdentity.Resolve(PlayerCallsign.Value);

        public readonly ConfigEntry<string> AwacsCallsign;

        public readonly ConfigEntry<float> SupportNearLocationMeters;

        public readonly ConfigEntry<bool> SubtitlesEnabled;

        public readonly ConfigEntry<bool> StyledSubtitles, SubtitleHudGreen, SubtitleMonitored;

        public readonly ConfigEntry<float> SubtitleScale, SubtitleWidth, SubtitleBottom, SubtitleBackdrop;

        public readonly ConfigEntry<bool> MapTaskBoardEnabled;

        public readonly ConfigEntry<float> PollIntervalSeconds;

        public readonly ConfigEntry<bool> SidecarStatusDisplay;



        // Sidecar

        public readonly ConfigEntry<bool> AutoStartSidecar;

        public readonly ConfigEntry<int> CacheSize;



        // Audio

        public readonly ConfigEntry<float> Volume;

        public readonly ConfigEntry<bool> RadioEffectEnabled;

        public readonly ConfigEntry<float> NoiseLevel;

        public readonly ConfigEntry<bool> CinematicRadioEnabled;

        public readonly ConfigEntry<float> RadioCharacter;

        public readonly ConfigEntry<float> RadioDistortion;

        public readonly ConfigEntry<float> RadioBreakup;

        public readonly ConfigEntry<bool> RadioCuesEnabled;

        public readonly ConfigEntry<float> RadioCueVolume;

        public readonly ConfigEntry<bool> RadioCueAtStart;

        public readonly ConfigEntry<bool> RadioCueAtEnd;

        public readonly ConfigEntry<RadioCueStyle> AwacsCue;

        public readonly ConfigEntry<RadioCueStyle> GroundCue;

        public readonly ConfigEntry<RadioCueStyle> TowerCue;

        public readonly ConfigEntry<bool> RadioSquelchEnabled;

        public readonly ConfigEntry<float> PushToTalkReceiveVolume;

        public readonly ConfigEntry<int> MaxConcurrentTransmissions;

        public readonly ConfigEntry<bool> SingleRadioChannel,IndependentRadioNets;

        public readonly ConfigEntry<bool> RadioNetsEnabled,RadioCommandMonitor,RadioNetDisplay,RadioTacticalMonitor,RadioAirMonitor,RadioFullCommandMonitor,RadioTowerMonitor,RadioHqMonitor,RadioHqUrgentAlwaysHeard;

        public readonly ConfigEntry<KeyboardShortcut> RadioChannelNext,RadioChannelPrevious,RadioMonitorCommandToggle,RadioMonitorSelectedToggle;

        public readonly ConfigEntry<bool> RadioInputDiagnostics;

        public readonly ConfigEntry<bool> RadioPanelExpanded;

        public readonly ConfigEntry<bool> RadioHudStyle;

        public readonly ConfigEntry<float> RadioHudX,RadioHudY,RadioHudOffsetY;

        public readonly ConfigEntry<float> RadioPanelScale,RadioPanelX,RadioPanelY;

        public readonly ConfigEntry<float> RadioCallGap;

        public readonly ConfigEntry<bool> RadioMissileAlerts;

        public readonly ConfigEntry<bool> OverlordVoiceEnabled;

        public readonly ConfigEntry<bool> VoicePoolEnabled;
        public readonly ConfigEntry<bool> SynthesisEnabled,ExternalTaskingAuthority;
        public readonly ConfigEntry<string> SynthesisVoices,SynthesisHelperPath;
        public readonly ConfigEntry<int> SynthesisRate;

        public readonly ConfigEntry<bool> RecordedRadioEnabled;

        public readonly ConfigEntry<bool> CommandAnnouncementsEnabled;


        public readonly ConfigEntry<bool> OccasionalHesitations;

        public readonly ConfigEntry<float> OverlordRadioStrength;

        public readonly ConfigEntry<string> TowerVoice;

        public readonly ConfigEntry<string> AwacsVoice;

        public readonly ConfigEntry<string> PlayerVoice;

        public readonly ConfigEntry<string> WingmanVoice;



        // Callouts

        public readonly ConfigEntry<bool> TakeoffCalls;

        public readonly ConfigEntry<bool> LandingCalls;

        public readonly ConfigEntry<bool> ApproachCalls;

        public readonly ConfigEntry<bool> RadioReceptionEnabled;

        public readonly ConfigEntry<float> RadioRelayRangeKm,RadioAirRelayRangeKm,RadioNavalRelayRangeKm,RadioAirfieldRelayRangeKm,RadioCommandPostRelayRangeKm,RadioReceptionStrength;

        public readonly ConfigEntry<bool> RadioRelayMapCoverage;

        public readonly ConfigEntry<bool> BrokenArrowEnabled;

        public readonly ConfigEntry<bool> ProceduralTower;

        public readonly ConfigEntry<bool> TowerAirspaceEnabled;

        public readonly ConfigEntry<string> ProceduralTowerStations;

        public readonly ConfigEntry<bool> NewContactCalls;

        public readonly ConfigEntry<float> ContactInfoCooldownSeconds;

        public readonly ConfigEntry<bool> PictureUpdateCalls;

        public readonly ConfigEntry<float> PictureIntervalSeconds;

        public readonly ConfigEntry<bool> VectorToTargetCalls;

        public readonly ConfigEntry<float> VectorIntervalSeconds;

        public readonly ConfigEntry<bool> SplashCalls;

        public readonly ConfigEntry<bool> MissileWarnings;

        public readonly ConfigEntry<bool> PlayerWeaponCalls;

        public readonly ConfigEntry<bool> PlayerDefensiveCalls;

        public readonly ConfigEntry<bool> PlayerEjectionCalls;

        public readonly ConfigEntry<bool> PlayerAcknowledgements;

        public readonly ConfigEntry<bool> InGameComms;

        public readonly ConfigEntry<bool> RtbCalls;

        public readonly ConfigEntry<bool> BattlefieldChatter;

        public readonly ConfigEntry<bool> GroundSupportRequests;

        public readonly ConfigEntry<bool> PostEngagementStatusChecks;

        public readonly ConfigEntry<bool> CasBriefings,CasProgressUpdates,CasTrackMarkers,RecordedCasBriefings;

        public readonly ConfigEntry<bool> LostGroupContactChecks;

        public readonly ConfigEntry<float> StatusCheckCooldownSeconds,StatusCheckQuietSeconds,StatusRegroupRangeM;

        public readonly ConfigEntry<bool> UrgentGroundSupportOnly;

        public readonly ConfigEntry<bool> GroundSupportMapHighlight;

        public readonly ConfigEntry<float> GroundSupportMarkerRadiusM;

        public readonly ConfigEntry<bool> StrikeOpportunities;

        public readonly ConfigEntry<float> GroundCombatAmbienceBoost;

        public readonly ConfigEntry<bool> GroundSupportHudMarker;

        public readonly ConfigEntry<bool> MissionMapZone, MissionHudMarker, FriendlyFormationLabels, FriendlyAircraftCallsigns;

        public readonly ConfigEntry<string> CallsignRolePools,CallsignTypeOverrides;

        public readonly ConfigEntry<float> ConvoyLabelMinPixelsPerKm;

        public readonly ConfigEntry<bool> CriticalContactsOnly;

        public readonly ConfigEntry<float> GroundCombatAmbience;

        public readonly ConfigEntry<float> GroundSupportGroupRadiusM;

        public readonly ConfigEntry<float> GroundSupportRepeatSeconds;



        // Voice commands

        public readonly ConfigEntry<bool> VoiceCommandsEnabled;

        public readonly ConfigEntry<bool> VoiceRequireProperCalls;

        public readonly ConfigEntry<bool> VoiceRequireTowerReadbacks;

        public readonly ConfigEntry<bool> VoiceRequestDriven;

        public readonly ConfigEntry<KeyCode> VoicePushToTalkKey;

        public readonly ConfigEntry<KeyCode> VoiceAirPushToTalkKey;

        public readonly ConfigEntry<string> VoiceMicrophoneDevice;

        public readonly ConfigEntry<float> VoiceMaxCommandSeconds;

        public readonly ConfigEntry<bool> VoiceShowRecognizedText;

        public readonly ConfigEntry<bool> LogVoiceTranscripts;



        // Immersion

        public readonly ConfigEntry<bool> HideObjectiveHudMarkers;

        public readonly ConfigEntry<bool> HideAirbaseHudMarkers;

        public readonly ConfigEntry<bool> HideMapObjectiveMarkers;



        public Config(ConfigFile f)

        {

            _file=f;

            FirstRunWelcomeSeen = f.Bind("Onboarding", "WelcomeSeen", false, "Whether the first-run welcome has been dismissed.");

            NvidiaSpeechEnabled = f.Bind("VoiceCommands", "UseNvidiaSpeechAddon", true, "Use the verified optional NVIDIA speech model when installed. Restart the game after changing this.");

            ContentDirectory=f.Bind("Installation","DataDirectory",System.IO.Path.GetFullPath(System.IO.Path.Combine(BepInEx.Paths.GameRootPath,"OVERWATCH-Data")),"Persistent radio data folder. NOMM code updates reuse it. Remove it separately if you want to reclaim downloaded files.");

            MonitoredRadioLevel=f.Bind("RadioNets","MonitoredLevel",.35f,new ConfigDescription("Level of other monitored channels while your selected channel is speaking. They return to full volume during silence.",new AcceptableValueRange<float>(0f,1f)));

            RadioReceiveMix.MonitoredGain=MonitoredRadioLevel.Value;

            MonitoredRadioLevel.SettingChanged+=(sender,args)=>RadioReceiveMix.MonitoredGain=MonitoredRadioLevel.Value;

            ReducedRadioCongestion=f.Bind("RadioNets","ReducedRadioCongestion",false,"Space out routine reports and casual chatter. Help requests, emergencies, weapons calls, Command priority broadcasts and replies to player requests keep their normal handling.");

            EasterEggsEnabled=f.Bind("EasterEggs","Enabled",true,"Rare original character cameos on existing friendly AI aircraft. The host chooses the shared identity; no aircraft are spawned or orders changed.");

            LawnmowerEnabled=f.Bind("EasterEggs","LawnmowerOne",true,"Allow the rare Maris gardener pilot, Lawnmower One.");

            DominicanPapiEnabled=f.Bind("EasterEggs","DominicanPapiSixNiner",true,"Allow the rare Dominican Papi Six-Niner pilot.");

            SoloEnabled=f.Bind("EasterEggs","SoloOne",true,"Allow Solo One, the nervous student pilot, on an existing friendly AI Compass.");

            EasterEggMusic=f.Bind("EasterEggs","PapiMusic",true,"Play the approved music bed only during Dominican Papi's transmissions.");

            LawnmowerMusic=f.Bind("EasterEggs","LawnmowerMusic",true,"Play the supplied song during Lawnmower One's transmissions after he finds the cockpit radio.");

            EasterEggChancePercent=f.Bind("EasterEggs","ChancePerMissionPercent",10f,new ConfigDescription("One roll per mission, at most one special pilot. Default 10 percent: approximately one in ten missions when the selected pilot has an eligible aircraft. Applies next mission; no repeated chance rolls per aircraft.",new AcceptableValueRange<float>(0f,10f)));

            EasterEggTalkIntervalSeconds=f.Bind("EasterEggs","ChatterIntervalSeconds",18f,new ConfigDescription("Minimum quiet gap between the rare pilot's routine Command conversations. Operational requests take precedence; real distress bypasses this gap.",new AcceptableValueRange<float>(10f,120f)));

            CallsignRolePools=f.Bind("Callsigns","RolePools","cargo=Bigbird;attack-helicopter=Cujo;transport-helicopter=Dustoff;fighter=Viper;attack-aircraft=Hawg;awacs=Wizard;electronic-warfare=Mage;aircraft=Nomad;large-warship=Leviathan/Kraken;medium-warship=Barracuda/Albacore;patrol-boat=Puffer;landing-craft=Skipper/Gator","Role=name/name pools, separated by semicolons. Names not previously finalized are editable defaults.");

            CallsignTypeOverrides=f.Bind("Callsigns","TypeOverrides","","Exact aircraft/ship code, definition key or display name = name/name pool; separate entries with semicolons. Overrides take priority for modded types.");

            ConvoyLabelMinPixelsPerKm=f.Bind("Callouts","ConvoyLabelMinPixelsPerKm",30f,"Show ordinary group labels only above this map density, in pixels/km at 1080p. Zero always shows them; accepted support labels remain available.");

            MissionMapZone = f.Bind("Callouts", "MissionMapZone", true, "Red area for standalone assigned missions only. Friendly assists have no hostile area circles.");

            MissionHudMarker = f.Bind("Callouts", "MissionHudMarker", true, "Red navigation brackets for assigned enemy tasks.");

            FriendlyFormationLabels = f.Bind("Callouts", "FriendlyFormationLabels", true, "Blue map circles and stable callsigns for moving friendly vehicle groups.");

            FriendlyAircraftCallsigns = f.Bind("Callouts", "FriendlyAircraftCallsigns", true, "Show friendly aircraft callsigns beneath aircraft types.");

            GroundCombatAmbienceBoost = f.Bind("Radio", "GroundCombatAmbienceBoost", 1.8f, new ConfigDescription("Extra combat background intensity; multiplies the existing ambience setting.", new AcceptableValueRange<float>(1f, 2.5f)));

            StrikeOpportunities = f.Bind("Callouts", "StrikeOpportunities", true, "Offer observed moving ground groups approaching friendly airbases when no nearby air defenses are spotted; does not guarantee no AA exists.");

            GroundSupportHudMarker = f.Bind("Callouts", "GroundSupportHudMarker", true, "Blue navigation brackets for the accepted support group. Does not select a weapon target.");

            GroundCombatAmbience = f.Bind("Radio", "GroundCombatAmbience", 0.18f, new ConfigDescription("Background gunfire and distant explosions on support requests; zero disables.", new AcceptableValueRange<float>(0f, 0.5f)));

            CriticalContactsOnly = f.Bind("Callouts", "CriticalContactsOnly", true, "Suppress ordinary new-contact announcements. Report observed hostile missile launches against friendly airbases and nuclear attacks instead.");

            MultiplayerSync=f.Bind("Multiplayer","SynchronizeRadio",true,"Synchronize friendly radio, callsigns and support-task ownership with an OVERWATCH host. Discovery uses one native team-chat capability check; custom packets are sent only to confirmed modded peers.");

            MultiplayerVoice=f.Bind("Multiplayer","PlayerRadioVoice",true,"Send microphone audio to friendly OVERWATCH peers only while holding the existing push-to-talk control. Uses the selected channel; local tower traffic is station scoped.");

            MultiplayerClientRadio = f.Bind("Multiplayer", "ExperimentalClientRadio", false, "Experimental private client-side radio over replicated game state. Does not synchronize support assignments, shared callsigns or chatter with the host. Enable only for the multiplayer compatibility playtest.");

            Enabled = f.Bind("General", "Enabled", true, "Master switch for all Overwatch functionality.");

            PlayerCallsign = f.Bind("General", "PlayerCallsign", "Falcon 1-1", "Local pilot identity used when a host has not assigned a shared callsign.");

            AwacsCallsign = f.Bind("General", "AwacsCallsign", "Overwatch", new ConfigDescription("Fixed controller identity; legacy setting is normalized to Overwatch.",null,new FixedControllerSetting()));

            AwacsCallsign.Value="Overwatch";

            AwacsCallsign.SettingChanged += (sender,args)=> {if(AwacsCallsign.Value!="Overwatch")AwacsCallsign.Value="Overwatch";};

            SupportNearLocationMeters=f.Bind("Ground Support","NearLocationMeters",2000f,new ConfigDescription("Say 'just north/south/etc' outside the base area but within this distance of its named centre. Recorded support pack only.",new AcceptableValueRange<float>(0f,10000f)));

            SubtitlesEnabled = f.Bind("General", "SubtitlesEnabled", true, "Display radio dialogue and the current station prompts.");

            HeadsetRadioEnabled=f.Bind("HeadsetRadio","Enabled",true,"Render shared radio state, subtitles and prompts on a stereo headset surface. Headset visibility requires a playtest.");

            HeadsetRadioScale=f.Bind("HeadsetRadio","Scale",1f,new ConfigDescription("Headset radio surface scale.",new AcceptableValueRange<float>(.75f,1.5f)));

            HeadsetRadioDistance=f.Bind("HeadsetRadio","Distance",2.2f,new ConfigDescription("Headset radio surface distance in metres.",new AcceptableValueRange<float>(1.5f,4f)));

            QuickRadioEnabled=f.Bind("DigitalRadio","Enabled",true,"Digital radial menu. Tap to open; buttons select, confirm and cancel. No microphone, pointer or analog wheel is required.");

            QuickRadioOpen=f.Bind("DigitalRadio","Open",new KeyboardShortcut(KeyCode.F10),"Tap to open or close the radio menu. Rebind to a spare keyboard or HOTAS button.");

            QuickRadioPrevious=f.Bind("DigitalRadio","Previous",new KeyboardShortcut(KeyCode.LeftArrow),"Previous radial choice.");

            QuickRadioNext=f.Bind("DigitalRadio","Next",new KeyboardShortcut(KeyCode.RightArrow),"Next radial choice.");

            QuickRadioUp=f.Bind("DigitalRadio","Up",new KeyboardShortcut(KeyCode.UpArrow),"Previous radial choice; digital hat input supported.");

            QuickRadioDown=f.Bind("DigitalRadio","Down",new KeyboardShortcut(KeyCode.DownArrow),"Next radial choice; digital hat input supported.");

            QuickRadioConfirm=f.Bind("DigitalRadio","Confirm",new KeyboardShortcut(KeyCode.Return),"Confirm the highlighted item. Opening or releasing a button does not send a request.");

            QuickRadioCancel=f.Bind("DigitalRadio","Cancel",new KeyboardShortcut(KeyCode.Backspace),"Back one page or close the radio menu. Backspace avoids the game's Escape/pause binding.");

            StyledSubtitles = f.Bind("Subtitles", "StyledRadioCaptions", true, "Show radio dialogue with speaker and channel labels, separate action prompts and audio-linked timing.");

            SubtitleHudGreen = f.Bind("Subtitles", "GreenHudText", false, "Use green HUD lettering instead of white dialogue and blue speaker labels.");

            SubtitleMonitored = f.Bind("Subtitles", "ShowMonitoredTraffic", true, "Show smaller captions for other audible radio channels while keeping selected-channel dialogue prominent.");

            SubtitleScale = f.Bind("Subtitles", "TextScale", 1f, new ConfigDescription("Radio caption text size.", new AcceptableValueRange<float>(.75f,1.7f)));

            SubtitleWidth = f.Bind("Subtitles", "Width", .7f, new ConfigDescription("Caption width as a fraction of the display; wide displays keep a readable centered column.", new AcceptableValueRange<float>(.4f,.95f)));

            SubtitleBottom = f.Bind("Subtitles", "BottomOffset", .09f, new ConfigDescription("Distance above the bottom of the display.", new AcceptableValueRange<float>(.02f,.4f)));

            SubtitleBackdrop = f.Bind("Subtitles", "BackdropOpacity", .62f, new ConfigDescription("Dark backing behind radio dialogue.", new AcceptableValueRange<float>(0f,.9f)));

            MapTaskBoardEnabled = f.Bind("HUD", "MapTaskBoard", true, "Add a TASK page to an unused native map-side MFD button. Lists current help calls and observed Overwatch target opportunities.");

            PollIntervalSeconds = f.Bind("General", "PollIntervalSeconds", 0.5f,

                new ConfigDescription("Game-state polling interval.", new AcceptableValueRange<float>(0.1f, 2f)));

            SidecarStatusDisplay = f.Bind("General", "SidecarStatusDisplay", true, "Show persistent recording, recognition, microphone and radio-panel readiness in the bottom-right corner. Loading is distinct from failure; ready remains visible.");



            AutoStartSidecar = f.Bind("Sidecar", "AutoStartSidecar", true, "Start the bundled local speech recognition worker.");

            CacheSize = f.Bind("Sidecar", "CacheSize", 100, "Maximum number of decoded recording clips retained by the local audio cache.");



            Volume = f.Bind("Audio", "Volume", 0.8f,

                new ConfigDescription("Radio voice volume.", new AcceptableValueRange<float>(0f, 1f)));

            RadioEffectEnabled = f.Bind("Audio", "RadioEffectEnabled", true, "Enable voice filtering, saturation and the configured transmission noise.");

            CinematicRadioEnabled = f.Bind("Audio", "CinematicRadioEnabled", true, "Use cinematic radio filtering and compression. Disable for the original radio effect.");

            RadioCharacter = f.Bind("Audio", "RadioCharacter", 0.65f,

                new ConfigDescription("Radio filter character. Approved preview uses 0.65.", new AcceptableValueRange<float>(0f, 1f)));

            RadioDistortion = f.Bind("Audio", "RadioDistortion", 0.72f,

                new ConfigDescription("Voice overload and grit. Approved refined preview uses 0.72.", new AcceptableValueRange<float>(0f, 1f)));

            RadioBreakup = f.Bind("Audio", "RadioBreakup", 0.85f,

                new ConfigDescription("Reception fades and static. Zero disables extra static and breakup.", new AcceptableValueRange<float>(0f, 1f)));

            RadioCuesEnabled = f.Bind("Audio", "RadioCuesEnabled", true, "Enable speaker-specific radio beeps.");

            RadioCueVolume = f.Bind("Audio", "RadioCueVolume", 0.5f,

                new ConfigDescription("Cue loudness relative to speech. Zero disables cues without adding silence.", new AcceptableValueRange<float>(0f, 1f)));

            RadioCueAtStart = f.Bind("Audio", "RadioCueAtStart", true, "PRC/MBITR double cue before speech. TowerBeep plays only at the end.");

            RadioCueAtEnd = f.Bind("Audio", "RadioCueAtEnd", true, "Single cue after speech.");

            AwacsCue = f.Bind("Audio", "AwacsCue", RadioCueStyle.Prc, "AWACS cue: Off, Prc, Mbitr, or TowerBeep.");

            GroundCue = f.Bind("Audio", "GroundCue", RadioCueStyle.Mbitr, "Identified ground-support speaker cue: Off, Prc, Mbitr, or TowerBeep.");

            TowerCue = f.Bind("Audio", "TowerCue", RadioCueStyle.TowerBeep, "Tower cue: Off, Prc, Mbitr, or TowerBeep.");

            RadioSquelchEnabled = f.Bind("Audio", "RadioSquelchEnabled", true, "Add short opening and closing squelch bursts to cinematic transmissions.");

            NoiseLevel = f.Bind("Audio", "NoiseLevel", 0.015f,

                new ConfigDescription("Level of noise added to the received voice processing.", new AcceptableValueRange<float>(0f, 0.2f)));

            PushToTalkReceiveVolume = f.Bind("Audio", "PushToTalkReceiveVolume", 0.25f,

                new ConfigDescription(

                    "Receive level during your own push-to-talk transmission: 0 is silent and 1 keeps the normal level.",

                    new AcceptableValueRange<float>(0f, 1f)));

            MaxConcurrentTransmissions = f.Bind("Audio", "MaxConcurrentTransmissions", 3,

                new ConfigDescription("Maximum Overwatch voice clips that may overlap.", new AcceptableValueRange<int>(1, 6)));

            IndependentRadioNets = f.Bind("RadioChannels", "IndependentPlayback", true, "One speaker per net; selected net has foreground priority and strongly ducks monitored nets. Disable to use the legacy SingleRadioChannel setting.");

            RadioNetsEnabled = f.Bind("RadioChannels", "Enabled", true, "Enable selectable Command, Tactical, Air-to-Air and Local Tower nets. Human voice networking and RF coverage are separate milestones.");

            SynthesisEnabled = f.Bind("Voice", "Synthesis.Enabled", true, "Speak lines that have no recording (sent in by other plug-ins) with PocketTTS, a voice program that runs outside the game, played through the radio effects. Off or unavailable: such lines show as captions only.");
            SynthesisVoices = f.Bind("Voice", "Synthesis.Voices", "", "Optional comma-separated list of PocketTTS voice names (fragments) to use for synthesised lines. Empty uses every voice the helper offers. Each speaker callsign keeps one voice.");
            SynthesisRate = f.Bind("Voice", "Synthesis.Rate", 2, new ConfigDescription("Speed of synthesised lines, -10 (slow) to 10 (fast). Sent to PocketTTS as speed 1 + Rate/20.", new AcceptableValueRange<int>(-10, 10)));
            SynthesisHelperPath = f.Bind("Voice", "Synthesis.HelperPath", "", "Folder of the PocketTTS helper program. Empty uses the 'pockettts' folder beside Overwatch.dll.");
            ExternalTaskingAuthority = f.Bind("Tasking", "ExternalAuthority", false, "Start-up default. When on, OVERWATCH makes no missions of its own because another plug-in owns tasking. A plug-in can switch it at run time.");

            RadioCommandMonitor = f.Bind("RadioChannels", "MonitorCommand", true, "Monitor Overwatch all-aircraft support broadcasts on other nets. Direct replies remain audible.");

            RadioTacticalMonitor = f.Bind("RadioChannels", "MonitorTactical", false, "Monitor routine ground movement, contact and fighting reports. Ordinary help requests use Command and remain filtered on Tower/Air-to-Air.");

            RadioAirMonitor = f.Bind("RadioChannels", "MonitorAirToAir", false, "Monitor friendly aircraft traffic while tuned to another net.");

            RadioNetDisplay = f.Bind("RadioChannels", "ShowDisplay", true, "Show the compact read-only radio panel. All controls use channel up/down, monitor selected channel and priority Command bindings.");

            RadioChannelNext = f.Bind("RadioChannels", "NextChannel", new KeyboardShortcut(KeyCode.PageUp,KeyCode.LeftControl), "Channel up. Rebind for HOTAS through the config manager.");

            RadioInputDiagnostics=f.Bind("Diagnostics","RadioInputDiagnostics",true,"Record configured radio/PTT control transitions and blocking reasons only while a mission has game focus. No typed text or keyboard activity from other applications. Disable to pause input diagnostics.");

            RadioChannelPrevious = f.Bind("RadioChannels", "PreviousChannel", new KeyboardShortcut(KeyCode.PageDown,KeyCode.LeftControl), "Channel down. Rebind for HOTAS through the config manager.");

            RadioMonitorCommandToggle = f.Bind("RadioChannels", "ToggleCommandMonitor", new KeyboardShortcut(KeyCode.Keypad0), "Toggle priority Command broadcasts independently of full-channel monitors.");

            RadioMonitorSelectedToggle = f.Bind("RadioChannels", "MonitorSelectedChannel", new KeyboardShortcut(KeyCode.Keypad5), "Toggle monitoring for the currently selected channel. That monitor stays enabled when you retune; press again on that channel to turn it off.");

            RadioFullCommandMonitor = f.Bind("RadioChannels", "MonitorFullCommand", false, "Monitor the full Command net after retuning. Distinct from priority Command broadcasts; explicit full monitoring includes ordinary help calls.");

            RadioTowerMonitor = f.Bind("RadioChannels", "MonitorTower", false, "Monitor the Tower net after retuning. Radio infrastructure and station-range behavior remain separate work.");

            RadioHqMonitor = f.Bind("RadioChannels", "MonitorHq", true, "Monitor the HQ net (command-centre traffic sent by other mods) after retuning. Turn off to hear HQ only while it is the selected channel.");

            RadioHqUrgentAlwaysHeard = f.Bind("RadioChannels", "HqUrgentAlwaysHeard", true, "Hear an Urgent HQ line (for example a nuclear warning or a lost base) even while HQ is not monitored. Turn off to mute HQ completely when it is neither selected nor monitored.");

            RadioPanelExpanded = f.Bind("RadioChannels", "ExpandedReceiverList", false, "Show an additional live speaker and volume row for each receiving channel. Compact mode keeps the original panel size. This adds no controls or key bindings.");

            RadioHudStyle = f.Bind("RadioChannels", "HudStyle", true, "Use a transparent green top-center radio HUD with live selected/monitored speakers. Turn off to use the boxed panel. Existing radio controls are unchanged.");

            RadioHudX = f.Bind("RadioChannels", "HudCenterX", .5f, new ConfigDescription("Horizontal center of the radio HUD, as a fraction of screen width.",new AcceptableValueRange<float>(0f,1f)));

            RadioHudY = f.Bind("RadioChannels", "HudTopY", .14f, new ConfigDescription("Top edge of the radio HUD, as a fraction of screen height. Adjust for aircraft, camera and field of view.",new AcceptableValueRange<float>(0f,1f)));

            RadioHudOffsetY = f.Bind("RadioChannels", "HudVerticalOffset", -.025f, new ConfigDescription("Extra vertical HUD offset, as a fraction of screen height. Negative moves upward; default raises the panel slightly without replacing its saved position.",new AcceptableValueRange<float>(-.25f,.25f)));

            RadioPanelScale = f.Bind("RadioChannels", "PanelScale", 1f, new ConfigDescription("Compact radio panel size, relative to display height.",new AcceptableValueRange<float>(.65f,1.8f)));

            RadioPanelX = f.Bind("RadioChannels", "PanelX", .015f, new ConfigDescription("Horizontal panel position, 0 left to 1 right.",new AcceptableValueRange<float>(0f,1f)));

            RadioPanelY = f.Bind("RadioChannels", "PanelY", .14f, new ConfigDescription("Vertical panel position, 0 top to 1 bottom.",new AcceptableValueRange<float>(0f,1f)));

            SingleRadioChannel = f.Bind("Audio", "SingleRadioChannel", true, "One Overwatch speaker at a time across AWACS, Tower, ground, and pilot. Overrides MaxConcurrentTransmissions.");

            RadioCallGap = f.Bind("Audio", "RadioCallGap", 0.25f,

                new ConfigDescription("Silence between complete transmissions in single-channel mode, including their beeps.", new AcceptableValueRange<float>(0f, 2f)));

            RadioMissileAlerts = f.Bind("Audio", "RadioMissileAlerts", false, "Enable Overwatch missile alerts. Off by default to leave warnings to the game/VWS. Also requires Callouts/MissileWarning.");

            OverlordVoiceEnabled = f.Bind("Audio", "OverlordVoiceEnabled", false, "Use the installed Overwatch recordings when the assigned voice pool is off.");

            CommandAnnouncementsEnabled = f.Bind("Callouts", "CommandAnnouncementsEnabled", true, "Observe local native authorization and mission announcements. Only exact approved Command recordings play; missing recordings stay silent.");

            RecordedRadioEnabled = f.Bind("Audio", "RecordedRadioEnabled", true, "Use the installed RecordedRadio library for verified common exchanges, with variation/repeat avoidance. Specific briefings and unusual conversations remain live.");


            VoicePoolEnabled = f.Bind("Audio", "VoicePoolEnabled", true, "Enable voice selection from the installed radio cast.");

            OccasionalHesitations = f.Bind("Audio", "OccasionalHesitations", true, "Rare short uh/um in eligible noncritical AWACS responses, at most once per 90 seconds per voice. No hesitation in clearances, readbacks, distress or urgent support calls.");

            OverlordRadioStrength = f.Bind("Audio", "OverlordRadioStrength", 0.65f,

                new ConfigDescription("Extra radio treatment on local cloned voices, including Overlord and the voice pool: 0 keeps the model's own sound, 0.65 blends in the approved radio treatment, 1 applies it fully. Cues remain separately controlled.", new AcceptableValueRange<float>(0f, 1f)));

            TowerVoice = f.Bind("Audio", "TowerVoice", "tower", "Recorded actor ID used for Tower.");

            AwacsVoice = f.Bind("Audio", "AwacsVoice", "awacs", "Recorded actor ID used for AWACS.");

            PlayerVoice = f.Bind("Audio", "PlayerVoice", "player", "Recorded actor ID used for player/pilot calls.");

            WingmanVoice = f.Bind("Audio", "WingmanVoice", "wingman", "Recorded actor ID used for captured in-game / wingman comms.");



            TakeoffCalls = f.Bind("Callouts", "Takeoff", true, "Enable the Tower departure clearance and airborne handoff exchange.");

            LandingCalls = f.Bind("Callouts", "Landing", true, "Enable landing clearance and the Tower recovery greeting.");

            ApproachCalls = f.Bind("Callouts", "Approach", true, "Tower approach calls.");

            RadioReceptionEnabled=f.Bind("RadioReception","Enabled",true,"First-pass receiver coverage from friendly radar relays and airborne radar aircraft; no terrain or full transmitter path simulation yet.");

            RadioRelayRangeKm=f.Bind("RadioReception","RadarRelayRangeKm",30f,"Gameplay base coverage radius for friendly radar relay buildings; altitude extends coverage.");

            RadioAirRelayRangeKm=f.Bind("RadioReception","AirRelayRangeKm",120f,"Gameplay base coverage radius for airborne radar-equipped friendly aircraft.");

            RadioNavalRelayRangeKm=f.Bind("RadioReception","NavalRelayRangeKm",20f,"Gameplay base coverage radius for friendly large-warship radio relays; altitude extends reception.");

            RadioAirfieldRelayRangeKm=f.Bind("RadioReception","AirfieldRelayRangeKm",30f,"Gameplay base coverage radius for owned land airfields with an identified operational control tower; capture activates coverage and tower loss removes it.");

            RadioCommandPostRelayRangeKm=f.Bind("RadioReception","CommandPostRelayRangeKm",20f,"Gameplay base coverage radius for friendly operational land airfields without a working control tower. Represents command-post radio equipment; tower loss falls back to this range.");

            RadioRelayMapCoverage=f.Bind("RadioReception","ShowMapCoverage",true,"Hover over a friendly relay icon to show its current receiver-altitude coverage and active/offline state.");

            RadioReceptionStrength=f.Bind("RadioReception","EffectStrength",.65f,"Reception breakup intensity, 0-1. Channel volume and monitoring ducking remain independent.");

            BrokenArrowEnabled = f.Bind("Callouts", "BrokenArrowEnabled", true, "Rare strategic airfield defense emergency. Requires verified capture pressure, a known ground breach, critical defender losses and a complete approved recorded voice bank.");

            TowerAirspaceEnabled = f.Bind("Callouts", "SharedApproachAreas", true, "Use adjoining approach sectors, local tower zones and same-channel handoffs. Runway clearances retain native and host traffic checks.");

            ProceduralTower = f.Bind("Callouts", "ProceduralTower", true, "Use staged fixed-wing airfield procedures with native assigned runways, traffic checks and landing-clearance evidence. Carrier/VTOL procedures retain their separate routing.");

            ProceduralTowerStations = f.Bind("Callouts", "ProceduralTowerStations", "*", "Stations with the complete procedural voice pack, separated by semicolons. Other towers retain existing behavior; * opts all airfields into the new procedures.");

            NewContactCalls = f.Bind("Callouts", "NewContact", true, "AWACS new-contact BRA calls.");

            ContactInfoCooldownSeconds = f.Bind("Callouts", "ContactInfoCooldownSeconds", 35f,

                new ConfigDescription(

                    "Time before routine reports may reuse an unchanged contact. Material position/aspect changes can qualify earlier.",

                    new AcceptableValueRange<float>(10f, 180f)));

            PictureUpdateCalls = f.Bind("Callouts", "PictureUpdate", true, "Periodic AWACS picture updates.");

            PictureIntervalSeconds = f.Bind("Callouts", "PictureIntervalSeconds", 45f,

                new ConfigDescription("Quiet interval between automatic threat-picture reports.", new AcceptableValueRange<float>(15f, 300f)));

            VectorToTargetCalls = f.Bind("Callouts", "VectorToTarget", true, "Enable target-navigation replies from Overwatch.");

            VectorIntervalSeconds = f.Bind("Callouts", "VectorIntervalSeconds", 20f,

                new ConfigDescription("Spacing applied to routine target-navigation announcements.", new AcceptableValueRange<float>(10f, 120f)));

            SplashCalls = f.Bind("Callouts", "SplashCalls", false, "Standalone splash / good-effect kill confirmations. CAS track updates remain independent.");

            MissileWarnings = f.Bind("Callouts", "MissileWarning", true, "Warn the pilot when an incoming missile is observed.");

            PlayerWeaponCalls = f.Bind("Callouts", "PlayerWeaponCalls", false, "Announce the pilot firing a weapon using its ordnance and seeker classification.");

            PlayerDefensiveCalls = f.Bind("Callouts", "PlayerDefensiveCalls", false, "Allow the pilot voice to react to a missile threat.");

            PlayerEjectionCalls = f.Bind("Callouts", "PlayerEjectionCalls", false, "Transmit a pilot distress call for a confirmed ejection.");

            PlayerAcknowledgements = f.Bind("Callouts", "PlayerAcknowledgements", false, "Allow automatic pilot replies after a completed transmission and a quiet receive interval.");

            InGameComms = f.Bind("Callouts", "InGameComms", true, "Pass received native mission messages into the radio dialogue workflow.");

            RtbCalls = f.Bind("Callouts", "RtbCalls", true, "Enable recovery guidance triggered by bingo fuel or a sustained inbound flight path.");

            BattlefieldChatter = f.Bind("Callouts", "BattlefieldChatter", false,

                "Allow short friendly-aircraft reports about observed departures, recoveries, weapon releases and defensive action. Old candidates expire and urgent radio takes precedence.");

            PostEngagementStatusChecks = f.Bind("Ground Support", "PostEngagementStatusChecks", true, "Enable reviewed post-assist status conversations. Requires matching approved recordings for the complete exchange.");

            CasBriefings=f.Bind("CAS", "CasBriefings", true, "Quick factual target briefings for accepted assists and assigned CAS tasks. Request with send targets or CAS brief.");

            RecordedCasBriefings=f.Bind("CAS","RecordedCasBriefings",true,"Assemble installed Overwatch CAS components from confirmed mission facts. Missing pieces use a whole-transmission local voice fallback; no cloud requests in game.");

            CasProgressUpdates=f.Bind("CAS", "CasProgressUpdates", true, "Aggregate confirmed target changes, additional reported attackers and lost tracks; no more than one update per twelve seconds.");

            CasTrackMarkers=f.Bind("CAS", "CasTrackMarkers", true, "Show compact red track brackets on the map and HUD; no per-target circles. Does not select native targets or issue AI orders.");


            LostGroupContactChecks=f.Bind("Ground Support","LostGroupContactChecks",true,"After a previously heard formation is confirmed lost, Overwatch can attempt spaced contact checks. Requires the complete recorded sequence, yields to other traffic, and never claims unverified casualties.");

            StatusCheckCooldownSeconds = f.Bind("Ground Support", "StatusCheckCooldownSeconds", 180f, "Global spacing between automatic status requests.");

            StatusCheckQuietSeconds = f.Bind("Ground Support", "StatusCheckQuietSeconds", 12f, "Quiet time after an audible completion thank-you before Overwatch checks status.");

            StatusRegroupRangeM = f.Bind("Ground Support", "StatusRegroupRangeM", 5000f, "Maximum nearby friendly ground-group range for a regroup request. This does not issue AI movement orders.");

            GroundSupportRequests = f.Bind("Callouts", "GroundSupportRequests", true,

                "Track attacked friendly formations and allow them to request assistance when radio interaction is available.");

            UrgentGroundSupportOnly = f.Bind("Callouts", "UrgentGroundSupportOnly", true,

                "Keep isolated contact quiet. Request support for losses, multiple attacked vehicles, or sustained fire; friendly bases use a shorter sustained-fire threshold.");

            GroundSupportMapHighlight = f.Bind("Callouts", "GroundSupportMapHighlight", true,

                "Show a blue map circle around an accepted friendly support group until the task ends. Follows its unit without changing targets or creating a gameplay exclusion zone.");

            GroundSupportMarkerRadiusM = f.Bind("Callouts", "GroundSupportMarkerRadiusM", 1000f,

                new ConfigDescription("Radius in meters of the blue support circle, using the map's normal geographic zoom scale.", new AcceptableValueRange<float>(100f, 2000f)));

            GroundSupportGroupRadiusM = f.Bind("Callouts", "GroundSupportGroupRadiusM", 1000f,

                new ConfigDescription(

                    "Maximum horizontal distance for joining an attacked vehicle to an existing support group.",

                    new AcceptableValueRange<float>(250f, 5000f)));

            GroundSupportRepeatSeconds = f.Bind("Callouts", "GroundSupportRepeatSeconds", 120f,

                new ConfigDescription(

                    "Repeat interval for an unanswered support request, subject to radio and urgency gates.",

                    new AcceptableValueRange<float>(60f, 300f)));



            VoiceCommandsEnabled = f.Bind("VoiceCommands", "Enabled", true,

                "Enable microphone requests to Tower, Overwatch and friendly units. Recognition runs locally in the bundled worker.");

            VoiceRequireProperCalls = f.Bind("VoiceCommands", "RequireProperCalls", true,

                "Require proper radio format: station, callsign, request â€” e.g. \"Tower, Falcon 1-1, request takeoff\" or \"Overwatch, this is Falcon 1-1, request picture\". Improper calls get a corrective reply instead of an answer.");

            VoiceRequireTowerReadbacks = f.Bind("VoiceCommands", "RequireTowerReadbacks", false,

                "Require an instruction readback containing your callsign and its runway or receiving station. Two unsuccessful response windows end that exchange and revoke the applicable clearance. Voice-command mode uses your spoken readback.");

            VoiceRequestDriven = f.Bind("VoiceCommands", "RequestDriven", true,

                "Use pilot requests to initiate clearances and navigation information when radio commands are available. Observed urgent events and enabled automatic reports can still interrupt.");

            VoiceAirPushToTalkKey=f.Bind("VoiceCommands","AirPushToTalkKey",KeyCode.Mouse4,"Hold for player AIR TO AIR radio regardless of the selected channel. No AI command recognition on this button. Supports KeyCode keyboard, mouse and JoystickButton values.");

            VoicePushToTalkKey = f.Bind("VoiceCommands", "PushToTalkKey", KeyCode.Mouse3,

                "Hold for the selected radio channel and AI commands; release to submit recognition. Supports keyboard, mouse and JoystickButton values.");

            VoiceMicrophoneDevice = f.Bind("VoiceCommands", "MicrophoneDevice", "",

                "Name of the capture device; leave blank to use the default microphone.");

            VoiceMaxCommandSeconds = f.Bind("VoiceCommands", "MaxCommandSeconds", 8f,

                new ConfigDescription("Maximum duration of one push-to-talk capture before it ends automatically.", new AcceptableValueRange<float>(2f, 20f)));

            LogVoiceTranscripts = f.Bind("Diagnostics", "LogVoiceTranscripts", false,

                "Include recognized player speech in local logs for debugging. Turn this off before sharing logs.");

            VoiceShowRecognizedText = f.Bind("VoiceCommands", "ShowRecognizedText", true,

                "Display the recognized pilot words before the addressed station replies.");



            HideObjectiveHudMarkers = f.Bind("Immersion", "HideObjectiveHudMarkers", false,

                "Remove floating mission-objective guidance from the HUD. Objective navigation remains available through radio requests.");

            HideAirbaseHudMarkers = f.Bind("Immersion", "HideAirbaseHudMarkers", false,

                "Remove friendly-base HUD labels while retaining native final-approach landing aids. Request recovery navigation through the radio.");

            HideMapObjectiveMarkers = f.Bind("Immersion", "HideMapObjectiveMarkers", false,

                "Suppress tactical-map objective symbols while retaining the objective list on the MFD.");

        }

    }

}















