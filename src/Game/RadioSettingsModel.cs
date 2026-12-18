using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace Overwatch.Game {
    internal sealed class RadioSetting {
        internal string Group,Label,Help; internal ConfigEntryBase Entry;
        internal float Min,Max; internal bool Binding,Percent;
        internal object Draft;
        internal RadioSetting(string group,string label,ConfigEntryBase entry,string help="",float min=0,float max=1,bool binding=false,bool percent=false) {
            Group=group;Label=label;Entry=entry;Help=help;Min=min;Max=max;Binding=binding;Percent=percent;Draft=entry.BoxedValue;
        }
    }
    internal sealed class RadioSettingsModel {
        internal readonly List<RadioSetting> Items=new List<RadioSetting>();
        readonly Config _cfg;
        internal RadioSettingsModel(Config c) {
            _cfg=c;
            Add("Audio","Radio volume",c.Volume,"Overall volume of received radio traffic.",0,1,false,true);
            Add("Audio","Monitored channels during selected traffic",c.MonitoredRadioLevel,"Other monitored channels return to full volume when your selected channel is silent.",0,1,false,true);
            Add("Audio","Separate radio nets",c.IndependentRadioNets,"Allow one transmission on each radio net at the same time.");
            Add("Audio","Radio filtering",c.RadioEffectEnabled);
            Add("Audio","Radio chirps",c.RadioCuesEnabled);
            Add("Audio","Chirp volume",c.RadioCueVolume,"",0,1,false,true);
            Add("Audio","Subtitles",c.SubtitlesEnabled);
            Add("Audio","Monitor Command priority",c.RadioCommandMonitor,"Hear Command priority broadcasts while tuned elsewhere.");
            Add("Audio","Monitor Command",c.RadioFullCommandMonitor);
            Add("Audio","Monitor Tactical",c.RadioTacticalMonitor);
            Add("Audio","Monitor Air-to-Air",c.RadioAirMonitor);
            Add("Audio","Monitor Tower",c.RadioTowerMonitor);
            Add("Audio","Monitor HQ",c.RadioHqMonitor);
            Add("Audio","Urgent HQ always heard",c.RadioHqUrgentAlwaysHeard,"Hear Urgent HQ lines even while HQ is not monitored.");
            Add("Voice & controls","Voice commands",c.VoiceCommandsEnabled);
            Add("Voice & controls","Digital radio menu",c.QuickRadioEnabled);
            Add("Voice & controls","Open radio menu",c.QuickRadioOpen,binding:true);
            Add("Voice & controls","Menu previous",c.QuickRadioPrevious,binding:true);
            Add("Voice & controls","Menu next",c.QuickRadioNext,binding:true);
            Add("Voice & controls","Menu up",c.QuickRadioUp,binding:true);
            Add("Voice & controls","Menu down",c.QuickRadioDown,binding:true);
            Add("Voice & controls","Menu confirm",c.QuickRadioConfirm,binding:true);
            Add("Voice & controls","Menu cancel",c.QuickRadioCancel,binding:true);
            Add("Voice & controls","Microphone",c.VoiceMicrophoneDevice,"Use Default for your Windows default recording device.");
            Add("Voice & controls","Selected-channel push-to-talk",c.VoicePushToTalkKey,"Hold to transmit on your selected channel.",binding:true);
            Add("Voice & controls","Air-to-Air push-to-talk",c.VoiceAirPushToTalkKey,"Hold to transmit directly on Air-to-Air.",binding:true);
            Add("Voice & controls","Channel up",c.RadioChannelNext,binding:true);
            Add("Voice & controls","Channel down",c.RadioChannelPrevious,binding:true);
            Add("Voice & controls","Monitor selected channel",c.RadioMonitorSelectedToggle,binding:true);
            Add("Voice & controls","Command priority toggle",c.RadioMonitorCommandToggle,binding:true);
            Add("Voice & controls","Show recognized speech",c.VoiceShowRecognizedText);
            Add("Voice & controls","Require Tower readbacks",c.VoiceRequireTowerReadbacks);
            Add("HUD","Styled radio subtitles",c.StyledSubtitles,"Speaker callsigns, channel labels and separate yellow radio instructions.");
            Add("HUD","Headset radio surface",c.HeadsetRadioEnabled);
            Add("HUD","Headset radio scale",c.HeadsetRadioScale,"",.75f,1.5f);
            Add("HUD","Headset radio distance",c.HeadsetRadioDistance,"Metres from the headset view.",1.5f,4f);
            Add("HUD","Green subtitle lettering",c.SubtitleHudGreen,"Turn off for white dialogue with blue callsign labels.");
            Add("HUD","Captions for monitored channels",c.SubtitleMonitored);
            Add("HUD","Subtitle text scale",c.SubtitleScale,"",.75f,1.7f);
            Add("HUD","Subtitle width",c.SubtitleWidth,"",.4f,.95f,false,true);
            Add("HUD","Subtitle bottom offset",c.SubtitleBottom,"",.02f,.4f,false,true);
            Add("HUD","Subtitle background",c.SubtitleBackdrop,"",0,.9f,false,true);
            Add("HUD","Show radio panel",c.RadioNetDisplay);
            Add("HUD","Map task board",c.MapTaskBoardEnabled,"Open TASK beside the tactical map to review help calls and request Overwatch tasking.");
            Add("HUD","Cockpit HUD style",c.RadioHudStyle);
            Add("HUD","Expanded radio panel",c.RadioPanelExpanded);
            Add("HUD","Panel scale",c.RadioPanelScale,"",.65f,1.8f);
            Add("HUD","HUD horizontal position",c.RadioHudX,"",0,1,false,true);
            Add("HUD","HUD vertical position",c.RadioHudY,"",0,1,false,true);
            Add("HUD","Task HUD markers",c.MissionHudMarker);
            Add("HUD","Friendly support HUD markers",c.GroundSupportHudMarker);
            Add("HUD","Friendly map callsigns",c.FriendlyFormationLabels);
            Add("HUD","Relay coverage on hover",c.RadioRelayMapCoverage);
            Add("Gameplay","Shared approach and tower areas",c.TowerAirspaceEnabled,"Approach manages arrivals outside local tower zones; both use the Tower channel.");
            Add("Gameplay","Aircraft chatter",c.BattlefieldChatter);
            Add("Gameplay","Reduced radio congestion",c.ReducedRadioCongestion,"Fewer routine reports and casual conversations. Help requests, emergencies, weapons calls and replies to you retain normal handling.");
            Add("Gameplay","Ground help requests",c.GroundSupportRequests);
            Add("Gameplay","Post-fight status checks",c.PostEngagementStatusChecks);
            Add("Gameplay","CAS briefings",c.CasBriefings);
            Add("Gameplay","CAS progress updates",c.CasProgressUpdates);
            Add("Gameplay","Broken Arrow calls",c.BrokenArrowEnabled);
            Add("Gameplay","Command announcements",c.CommandAnnouncementsEnabled);
            Add("Gameplay","Radio reception",c.RadioReceptionEnabled);
            Add("Gameplay","Reception breakup",c.RadioReceptionStrength,"",0,1,false,true);
            Add("Easter eggs","Rare special pilots",c.EasterEggsEnabled,"The host chooses a rare character for an existing friendly AI Cricket or Compass. No extra aircraft are spawned.");
            Add("Easter eggs","Lawnmower One",c.LawnmowerEnabled);
            Add("Easter eggs","Dominican Papi Six-Niner",c.DominicanPapiEnabled);
            Add("Easter eggs","Solo One",c.SoloEnabled,"Nervous student pilot on a friendly AI Compass.");
            Add("Easter eggs","Music on Papi broadcasts",c.EasterEggMusic);
            Add("Easter eggs","Music on Lawnmower broadcasts",c.LawnmowerMusic,"Starts after he discovers the cockpit radio.");
            Add("Easter eggs","Character chatter interval",c.EasterEggTalkIntervalSeconds,"Minimum seconds between routine conversations. Damage and distress react immediately.",10,120);
            Add("Easter eggs","Appearance chance per mission",c.EasterEggChancePercent,"Default 10%: approximately one in ten missions when an eligible aircraft is available. At most one special pilot; changes take effect next mission.",0,10);
        }
        void Add(string group,string label,ConfigEntryBase entry,string help="",float min=0,float max=1,bool binding=false,bool percent=false)=>Items.Add(new RadioSetting(group,label,entry,help,min,max,binding,percent));
        internal void Discard(){foreach(var x in Items)x.Draft=x.Entry.BoxedValue;}
        internal bool Apply(out string message) {
            foreach(var x in Items)if(x.Draft is float f&&(float.IsNaN(f)||float.IsInfinity(f)||f<x.Min||f>x.Max)){message="Check the value for "+x.Label+".";return false;}
            var bindings=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var x in Items)if(x.Binding){string key=x.Draft.ToString();if(key=="None")continue;if(!bindings.Add(key)){message="Two radio controls use "+key+". Choose different bindings.";return false;}}
            foreach(var x in Items)if(!Equals(x.Entry.BoxedValue,x.Draft))x.Entry.BoxedValue=x.Draft;
            _cfg.Save();message="OVERWATCH settings applied.";return true;
        }
    }
}
