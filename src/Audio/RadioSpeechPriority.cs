using Overwatch.Comms;
namespace Overwatch.Audio
{
    internal static class RadioSpeechPriority
    {
        // Routine=0, Contact=1, Engagement=2, Urgent=3, Emergency=4.
        // Direct responses retain Urgent priority so ambient traffic cannot bury a reply.
        internal static int Resolve(RadioEventType type,int priority)
        { return System.Math.Max(Of(type),System.Math.Min(4,priority)); }
        internal static int ForDispatch(RadioEventType type,int directorPriority)
        {
            if(type>=RadioEventType.ExternalCommand)return Overwatch.Api.ApiMap.SpeechRank(directorPriority);
            if(FriendlyFireTypes.Speech(type))return directorPriority>=90?4:3;
            if(type==RadioEventType.GroundSupportHail||type==RadioEventType.GroundSupportLead)
                return directorPriority>=90?4:directorPriority>=70?3:2;
            return Of(type);
        }
        internal static int Of(RadioEventType type)
        {
            switch(type)
            {
                case RadioEventType.CommandAuthorization:return 4;
                case RadioEventType.CommandMission:return 3;
                case RadioEventType.FriendlyFireGround:case RadioEventType.FriendlyFireAir:case RadioEventType.FriendlyFireNaval:case RadioEventType.FriendlyFireTower:case RadioEventType.FriendlyFireControl:case RadioEventType.FriendlyFireCommand:return 3;
                case RadioEventType.EasterEggChatter:case RadioEventType.EasterEggControl:
                case RadioEventType.EasterEggEvent:case RadioEventType.EasterEggEmergency:
                case RadioEventType.EasterEggLossBurst:return 3;
                case RadioEventType.EasterEggIntro:case RadioEventType.EasterEggFinalCall:return 4;
                case RadioEventType.TowerGoAround:case RadioEventType.TowerImpact:case RadioEventType.BrokenArrowCall:case RadioEventType.BrokenArrowControl:return 4;
                case RadioEventType.TowerThreatReport:case RadioEventType.TowerLossCheck:case RadioEventType.TowerLossBroadcast:case RadioEventType.TowerCevRequest:return 3;
                case RadioEventType.NavalContact:return 0;
                case RadioEventType.NavalRequest:case RadioEventType.NavalCoordination:case RadioEventType.NavalIntercom:return 2;
                case RadioEventType.NavalSupportAcknowledged:case RadioEventType.NavalReply:case RadioEventType.NavalDamage:return 3;
                case RadioEventType.NavalWarning:case RadioEventType.NavalBrace:case RadioEventType.NavalSinking:return 4;
                case RadioEventType.VoiceCommandResponse: case RadioEventType.SupportHandoff:
                case RadioEventType.CounterBatteryControl: case RadioEventType.RequestedPicture:
                case RadioEventType.CasBriefing: case RadioEventType.CasSupportComplete: case RadioEventType.FriendlyPilotEvent:
                case RadioEventType.TowerTakeoff: case RadioEventType.TowerFinal: case RadioEventType.TowerAirborne:
                case RadioEventType.GroundSupportAcknowledged: case RadioEventType.GroundSupportVector: return 3;
                case RadioEventType.NuclearMassLaunch:case RadioEventType.NuclearImpactLocations:case RadioEventType.CriticalThreat: case RadioEventType.MissileThreat: return 4;
                case RadioEventType.CounterBatteryOffer:case RadioEventType.LostContactCheck: case RadioEventType.CasProgress: case RadioEventType.SupportCoordination: case RadioEventType.GroundSupportLead: case RadioEventType.GroundSupportHail: return 2;
                case RadioEventType.GroundRoutineChatter:case RadioEventType.BattlefieldChatter: case RadioEventType.StrikeOpportunity: return 0;
                default: return 1;
            }
        }
        internal static bool FinishOnCancel(RadioEventType type)
        {
            return type==RadioEventType.NuclearMassLaunch||type==RadioEventType.NuclearImpactLocations||type==RadioEventType.BrokenArrowControl||type==RadioEventType.TowerLossCheck||type==RadioEventType.TowerLossBroadcast||type==RadioEventType.TowerCevRequest||type == RadioEventType.GroundRoutineChatter || type == RadioEventType.SupportCoordination || type == RadioEventType.PostEngagementRequest || type == RadioEventType.PostEngagementReport || type == RadioEventType.PostEngagementAck ||
                type == RadioEventType.GroundSupportLead || type == RadioEventType.GroundSupportHail || type == RadioEventType.GroundSupportAcknowledged ||
                type == RadioEventType.GroundSupportVector || type == RadioEventType.SupportHandoff || type == RadioEventType.BattlefieldChatter;
        }
    }
}
