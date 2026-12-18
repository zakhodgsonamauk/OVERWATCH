namespace Overwatch.Comms{
 // Stable IDs are separate from audio priority; Auto accommodates older callers.
 internal enum RadioNet{Auto=0,Command=1,Tactical=2,Air=3,Tower=4,Hq=5}
 internal static class RadioNetPolicy{
  // One slot per RadioNet value (Auto..Hq). Size every per-net array with this, never a literal:
  // a literal 5 missed Hq=5 and threw IndexOutOfRange every frame (game 2026-12-18).
  internal const int SlotCount=(int)RadioNet.Hq+1;
  internal static RadioNet Step(RadioNet selected,int direction){
   int n=(int)selected;if(n<1||n>5)n=1;
   return (RadioNet)(1+(n-1+(direction<0?4:1))%5);
  }
  internal static string Name(RadioNet net){switch(net){case RadioNet.Command:return "COMMAND";case RadioNet.Tactical:return "TACTICAL";case RadioNet.Air:return "AIR TO AIR";case RadioNet.Tower:return "LOCAL TOWER";case RadioNet.Hq:return "HQ";default:return "AUTO";}}
  internal static RadioNet For(RadioRole role,RadioEventType type){
   if(type>=RadioEventType.ExternalCommand)return type==RadioEventType.ExternalHq?RadioNet.Hq:type==RadioEventType.ExternalTactical?RadioNet.Tactical:type==RadioEventType.ExternalAir?RadioNet.Air:type==RadioEventType.ExternalTower?RadioNet.Tower:RadioNet.Command;
   if(FriendlyFireTypes.Speech(type))return RadioNet.Command;
   if(type==RadioEventType.TowerNuclearPanic)return RadioNet.Command;
   if(type==RadioEventType.TowerLossCheck)return RadioNet.Tower;
   if(role==RadioRole.Tower||role==RadioRole.PlayerTower)return RadioNet.Tower;
   if(role==RadioRole.Awacs||role==RadioRole.PlayerAwacs)return RadioNet.Command;
   switch(type){
    case RadioEventType.EasterEggChatter:case RadioEventType.EasterEggControl:case RadioEventType.EasterEggEvent:case RadioEventType.EasterEggEmergency:case RadioEventType.EasterEggIntro:case RadioEventType.EasterEggLossBurst:case RadioEventType.EasterEggFinalCall:return RadioNet.Command;
    case RadioEventType.NavalContact:case RadioEventType.NavalIntercom:case RadioEventType.NavalWarning:case RadioEventType.NavalBrace:case RadioEventType.NavalDamage:return RadioNet.Tactical;
    case RadioEventType.NavalSinking:case RadioEventType.NavalRequest:case RadioEventType.NavalCoordination:case RadioEventType.NavalSupportAcknowledged:return RadioNet.Command;
    case RadioEventType.NavalReply:return RadioNet.Tactical;
    // Actual help requests use Command; routine contact/fighting reports use Tactical.
    case RadioEventType.GroundSupportHail:case RadioEventType.GroundSupportLead:case RadioEventType.GroundSupportAcknowledged:return RadioNet.Command;
    case RadioEventType.GroundRoutineChatter:return RadioNet.Tactical;
    case RadioEventType.GroundSupportCompleted:case RadioEventType.GroundSupportDeclined:case RadioEventType.PostEngagementReport:return RadioNet.Tactical;
    case RadioEventType.BattlefieldChatter:case RadioEventType.FriendlyWeaponCall:case RadioEventType.FriendlyDefensiveCall:case RadioEventType.FriendlyPilotEvent:case RadioEventType.FriendlyPilotRtb:case RadioEventType.PlayerWeaponCall:case RadioEventType.PlayerDefensiveCall:case RadioEventType.PlayerEjectionCall:return RadioNet.Air;
    default:return RadioNet.Command;
   }
  }
  internal static bool Direct(RadioEventType type){switch(type){
   case RadioEventType.TowerAirborne:return true;
   case RadioEventType.TowerGoAround:return true;
   case RadioEventType.NavalReply:case RadioEventType.NavalSinking:case RadioEventType.NavalSupportAcknowledged:return true;
   case RadioEventType.VoiceCommandResponse:case RadioEventType.RequestedPicture:case RadioEventType.GroundSupportAcknowledged:case RadioEventType.GroundSupportCompleted:case RadioEventType.GroundSupportDeclined:case RadioEventType.GroundSupportCanceled:case RadioEventType.GroundSupportVector:case RadioEventType.SupportHandoff:case RadioEventType.CasBriefing:case RadioEventType.CasProgress:case RadioEventType.CasSupportComplete:case RadioEventType.CounterBatteryControl:case RadioEventType.PostEngagementRequest:case RadioEventType.PostEngagementReport:case RadioEventType.PostEngagementAck:case RadioEventType.LostContactCheck:case RadioEventType.TowerTakeoff:case RadioEventType.TowerApproach:case RadioEventType.TowerFinal:case RadioEventType.TowerLanded:return true;
   default:return false;}}
  internal static bool Receive(bool enabled,RadioNet selected,bool monitorCommand,RadioRole role,RadioEventType type,int priority,bool monitorTactical=false,bool monitorAir=false,bool monitorFullCommand=false,bool monitorTower=false,bool monitorHq=false,bool hqUrgentAlwaysHeard=true){
   if(!enabled||RadioRoles.IsPlayerRole(role)||role==RadioRole.System)return true;
   var net=For(role,type);if(net==selected||Direct(type))return true;
   // HQ: heard when selected or monitored; an Urgent line is also heard while unmonitored unless the switch is off.
   if(net==RadioNet.Hq)return monitorHq||hqUrgentAlwaysHeard&&priority>=HqUrgentRank;
   if(monitorCommand&&(FriendlyFireTypes.Speech(type)||EasterConversation.PriorityBroadcast(type)))return true;
   if(type==RadioEventType.TowerNuclearPanic&&monitorCommand)return true;
   if(net==RadioNet.Command&&(type==RadioEventType.GroundSupportHail||type==RadioEventType.GroundSupportLead||type==RadioEventType.NavalRequest||type==RadioEventType.BrokenArrowCall))return selected==RadioNet.Command||selected==RadioNet.Tactical||monitorFullCommand;
   if(type==RadioEventType.MissileThreat)return true; // Own-aircraft warning, not passive net monitoring.
   if(net==RadioNet.Tactical&&monitorTactical||net==RadioNet.Air&&monitorAir||net==RadioNet.Command&&monitorFullCommand||net==RadioNet.Tower&&monitorTower)return true;
   return monitorCommand&&role==RadioRole.Awacs&&(type==RadioEventType.SupportCoordination||type==RadioEventType.CounterBatteryOffer||type==RadioEventType.NavalCoordination||type==RadioEventType.TowerLossBroadcast||type==RadioEventType.TowerCevRequest||type==RadioEventType.BrokenArrowControl||type==RadioEventType.CriticalThreat||type==RadioEventType.NuclearMassLaunch||type==RadioEventType.NuclearImpactLocations||type==RadioEventType.CommandAuthorization||type==RadioEventType.CommandMission);
  }
  /// <summary>Speech rank (0..4) an Urgent API line carries; only an Urgent HQ line is heard while HQ is unmonitored.</summary>
  internal const int HqUrgentRank=4;
  /// <summary>Why a line that is heard plays: selected, monitored, urgent, direct, player or system; null when it is not heard.</summary>
  internal static string Why(bool enabled,RadioNet selected,bool monitorCommand,RadioRole role,RadioEventType type,int priority,bool monitorTactical=false,bool monitorAir=false,bool monitorFullCommand=false,bool monitorTower=false,bool monitorHq=false,bool hqUrgentAlwaysHeard=true){
   if(!enabled||role==RadioRole.System)return "system";
   if(RadioRoles.IsPlayerRole(role))return "player";
   if(!Receive(enabled,selected,monitorCommand,role,type,priority,monitorTactical,monitorAir,monitorFullCommand,monitorTower,monitorHq,hqUrgentAlwaysHeard))return null;
   var net=For(role,type);
   if(net==selected)return "selected";
   if(Direct(type))return "direct";
   if(net==RadioNet.Hq)return monitorHq?"monitored":"urgent";
   if(net==RadioNet.Tactical&&monitorTactical||net==RadioNet.Air&&monitorAir||net==RadioNet.Command&&monitorFullCommand||net==RadioNet.Tower&&monitorTower)return "monitored";
   return monitorCommand&&(FriendlyFireTypes.Speech(type)||EasterConversation.PriorityBroadcast(type)||role==RadioRole.Awacs&&net==RadioNet.Command)?"monitored":"urgent";
  }
  /// <summary>The log line for a line dropped because its net is neither tuned nor monitored.</summary>
  internal static string NotHeardLine(RadioNet net,string text){string t=text??"";if(t.Length>60)t=t.Substring(0,60);return "Radio not heard ("+Name(net)+" not tuned or monitored): "+t;}
  internal static RadioNet Transmit(RadioNet selected,VoiceStation addressed){return addressed==VoiceStation.Awacs?RadioNet.Command:addressed==VoiceStation.Tower?RadioNet.Tower:selected;}
 }
}
