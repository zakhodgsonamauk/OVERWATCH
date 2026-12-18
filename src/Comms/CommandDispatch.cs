using System;
using System.Collections.Generic;
using Overwatch.Game;
using Overwatch.Speech;

namespace Overwatch.Comms
{
    internal sealed partial class CommsDirector
    {
        sealed class CommandContext
        {
            internal Snapshot World;internal VoiceIntent Intent;internal string Pilot,Text;internal float Now;internal bool NamedTrack;internal int SupportCount;
        }
        static readonly Dictionary<VoiceIntentKind,Action<CommsDirector,CommandContext>> CommandRoutes=CreateCommandRoutes();
        static Dictionary<VoiceIntentKind,Action<CommsDirector,CommandContext>> CreateCommandRoutes()
        {
            var routes=new Dictionary<VoiceIntentKind,Action<CommsDirector,CommandContext>>();
            routes.Add(VoiceIntentKind.RequestTakeoff,(d,c)=>d.RespondTakeoff(c.World,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestLanding,(d,c)=>d.RespondLanding(c.World,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestApproach,(d,c)=>d.RespondApproach(c.World,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.DeclareEmergencyArrival,(d,c)=>d.RespondEmergencyArrival(c.World,c.Pilot));
            foreach(var kind in new[]{VoiceIntentKind.ReportFieldInSight,VoiceIntentKind.ReportGoAround,VoiceIntentKind.ReportRunwayVacated})
                routes.Add(kind,(d,c)=>d.RespondProcedureReport(c.World,c.Pilot,c.Intent.Kind));
            routes.Add(VoiceIntentKind.RequestCasBriefing,(d,c)=>d.RespondCasBrief(c.World,c.Pilot));
            routes.Add(VoiceIntentKind.RequestPicture,(d,c)=>d.RespondPicture(c.World,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestVector,(d,c)=>{
                if(c.NamedTrack)d.RespondNamedTrack(c.World,c.Text,c.Now,c.Pilot);
                else if(!d._groundSupport.TryRespondNamedVector(c.World,c.Text,c.Now,c.Pilot))d.RespondVector(c.World,c.Now,c.Pilot);
            });
            routes.Add(VoiceIntentKind.RequestVectorGroundSupport,(d,c)=>d._groundSupport.RespondVector(c.World,c.Text,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestAssignedAssistVector,(d,c)=>{if(c.Intent.Station==VoiceStation.Awacs)d.RespondAssignedAssistVector(c.World,c.Pilot);});
            routes.Add(VoiceIntentKind.RequestVectorObjective,(d,c)=>d.RespondVectorObjective(c.World,c.Now,c.Pilot,c.Intent.ObjectiveQuery));
            routes.Add(VoiceIntentKind.RequestObjectiveList,(d,c)=>d.RespondObjectiveList(c.World,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestVectorHome,(d,c)=>d.RespondVectorHome(c.World,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.ReportReturnToBase,(d,c)=>d.RespondPlayerRtb(c.World,c.Text,c.Intent,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.DeclareWinchester,(d,c)=>d.SetAwacsTrafficMode(AwacsTrafficMode.Winchester,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestAwacsQuiet,(d,c)=>d.SetAwacsTrafficMode(AwacsTrafficMode.Quiet,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestAwacsResume,(d,c)=>d.SetAwacsTrafficMode(AwacsTrafficMode.Normal,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.SetMissionRole,(d,c)=>d.RespondMissionRoleCheckIn(c.World,c.Intent.MissionRole,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RequestRepeatLast,(d,c)=>d.RespondRepeatLast(c.Intent.Station,c.Now,c.Pilot));
            routes.Add(VoiceIntentKind.RadioCheck,(d,c)=>d.CommandReply(c,"radio_check"));
            routes.Add(VoiceIntentKind.CheckIn,(d,c)=>{
                if(c.Intent.Station==VoiceStation.Tower)d.CommandReply(c,"say_again");else d.RespondAwacsCheckIn(c.World,c.Now,c.Pilot);
            });
            routes.Add(VoiceIntentKind.ReportAirborne,(d,c)=>{
                if(c.Intent.Station!=VoiceStation.Tower)d.RespondAwacsCheckIn(c.World,c.Now,c.Pilot);
                else if(!c.World.Player.Grounded)d.QueueVoiceResponse(RadioRole.Tower,RadioEventType.VoiceCommandResponse,"tower_proc_handoff",d.VoiceSlots(c.Pilot),c.Now);
            });
            routes.Add(VoiceIntentKind.CancelTask,(d,c)=>{
                if(c.Intent.Station==VoiceStation.Awacs)d.CancelPlayerAssignment(c.Now,c.Pilot);
                else d.QueueVoiceResponse(RadioRole.Tower,RadioEventType.VoiceCommandResponse,"tower_unable",d.VoiceSlots(c.Pilot),c.Now);
            });
            routes.Add(VoiceIntentKind.AcceptSupportRequest,(d,c)=>{
                if(c.SupportCount>0&&d.QueueUnitClarification(c.World))return;
                d.QueueVoiceResponse(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,c.SupportCount>0?"awacs_ground_support_ambiguous":"awacs_no_ground_support",d.VoiceSlots(c.Pilot),c.Now);
            });
            return routes;
        }
        void CommandReply(CommandContext context,string family)
        {
            bool tower=context.Intent.Station==VoiceStation.Tower;
            QueueVoiceResponse(tower?RadioRole.Tower:RadioRole.Awacs,RadioEventType.VoiceCommandResponse,family+(tower?"_tower":"_awacs"),VoiceSlots(context.Pilot),context.Now);
        }
        void RespondRepeatLast(VoiceStation requestedStation,float now,string callsign)
        {
            bool tower=requestedStation==VoiceStation.Tower;
            var station=tower?VoiceStation.Tower:VoiceStation.Awacs;
            var role=tower?RadioRole.Tower:RadioRole.Awacs;
            string controller=tower?RadioNetPanel.TowerStation:_config.AwacsCallsign.Value;
            bool available=_stationTransmissionHistory.CanResolveFollowup(station,controller,now,now);
            if(available&&_stationTransmissionHistory.TryGet(station,out string previous))
                QueueText(role,RadioEventType.VoiceCommandResponse,previous,now,VoiceResponsePriority,4,0,false,duplicateWindowSeconds:0,bypassStartupHold:true);
            else QueueVoiceResponse(role,RadioEventType.VoiceCommandResponse,tower?"tower_nothing_to_repeat":"awacs_nothing_to_repeat",VoiceSlots(callsign),now);
        }
        void DispatchCommand(Snapshot world,VoiceIntent intent,string text,string pilot,float now,bool namedTrack,int supportCount)
        {
            var context=new CommandContext{World=world,Intent=intent,Text=text,Pilot=pilot,Now=now,NamedTrack=namedTrack,SupportCount=supportCount};
            ObserveAvailability(AvailabilityOf(intent,text),text);
            if(CommandRoutes.TryGetValue(intent.Kind,out var route)){route(this,context);return;}
            bool thanks=_config.RecordedRadioEnabled.Value&&_config.VoicePoolEnabled.Value&&intent.Station!=VoiceStation.Tower&&RecordedRadioPolicy.IsCourtesy(text);
            if(thanks&&RecordedRadioLibrary.Current.TryPick("overlord","thanks",VoiceSlots(pilot),out var recording))
                QueueText(RadioRole.Awacs,RadioEventType.VoiceCommandResponse,recording.Text,now,VoiceResponsePriority,4,0,false,bypassStartupHold:true,recordedVoice:Audio.VoicePoolPolicy.Prefix+recording.Voice);
            else if(!ApiUnmatched(text,intent.Station==VoiceStation.Tower?RadioNet.Tower:RadioNet.Command,intent.Station,now))CommandReply(context,"say_again");
        }
        bool ValidateRadioDiscipline(VoiceIntent intent,string text,string pilot,bool casual,float now)
        {
            if(intent.Kind==VoiceIntentKind.DeclareWinchester||intent.Kind==VoiceIntentKind.SetMissionRole&&VoiceIntentParser.ContainsMissionCommandWord(text))return true;
            if(intent.Station==VoiceStation.Unspecified)return false;
            if(!_config.VoiceRequireProperCalls.Value)return true;
            string correction=!intent.StationAddressed?"radio_format_unaddressed":!intent.CallsignSpoken&&!casual?intent.Station==VoiceStation.Tower?"radio_format_no_callsign_tower":"radio_format_no_callsign_awacs":null;
            if(correction==null)return true;
            QueueVoiceResponse(correction.EndsWith("tower",StringComparison.Ordinal)?RadioRole.Tower:RadioRole.Awacs,RadioEventType.VoiceCommandResponse,correction,VoiceSlots(pilot),now);
            return false;
        }
    }
}
