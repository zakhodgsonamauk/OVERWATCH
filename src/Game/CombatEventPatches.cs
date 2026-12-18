using System.Collections.Generic;
using HarmonyLib;
using Overwatch.Comms;

namespace Overwatch.Game
{
    internal static class NativeEventFacts
    {
        internal static RadioEvent Unit(RadioEventType kind,global::Unit source,bool display=false)
        {
            var fact=new RadioEvent();fact.Type=kind;
            if(source==null)return fact;
            fact.SubjectId=GameAdapter.PersistentId(source);fact.Position=GameAdapter.PositionOf(source);
            fact.SubjectName=display?GameAdapter.DisplayName(source):GameAdapter.RadioName(source);
            fact.SubjectIsAircraft=source is Aircraft;fact.SubjectIsMissile=source is Missile;
            fact.SubjectIsFriendly=WeaponPatchHelpers.IsFriendlyAiAircraftIncludingDisabled(source);
            return fact;
        }
    }
    [HarmonyPatch(typeof(KillDisplay),"DisplayKill")]
    internal static class KillDisplayPatch
    {
        static void Postfix(PersistentUnit killedUnit)
        {
            if(killedUnit==null)return;
            var fact=NativeEventFacts.Unit(RadioEventType.PlayerKill,killedUnit.unit,true);
            if(killedUnit.unit==null){fact.SubjectId=killedUnit.id.Id;fact.SubjectName=killedUnit.unitName;}
            RadioEventBus.Enqueue(fact);
        }
    }
    [HarmonyPatch(typeof(global::Unit),"ReportKilled",new System.Type[]{typeof(KillCause)})]
    internal static class UnitReportKilledPatch
    {
        static void Postfix(global::Unit __instance,Dictionary<PersistentID,float> ___damageCredit)
        {
            if(__instance==null)return;
            var fact=NativeEventFacts.Unit(RadioEventType.UnitDestroyed,__instance);
            float clock=GameAdapter.NativeRadioTime();
            EasterRescueTelemetry.Destroyed(__instance,___damageCredit);
            RadioReceptionWorld.Destroyed(fact.SubjectId);NavalEvidence.Current.Destroyed(fact.SubjectId,clock);
            if(NativeTowerIncidents.Enabled)NativeTowerIncidents.ConfirmedDestroyed(fact.SubjectId,clock);
            if(__instance is Aircraft aircraft)
            {
                PilotEventMemory.Destroyed(fact.SubjectId);
                if(WeaponPatchHelpers.IsLocalPlayerAircraft(aircraft)&&!aircraft.HasEjected())
                    RadioEventBus.Enqueue(NativeEventFacts.Unit(RadioEventType.PlayerAircraftDestroyed,aircraft,true));
            }
            RadioEventBus.Enqueue(fact);
        }
    }
    [HarmonyPatch(typeof(Aircraft),"LockedByMissile")]
    internal static class AircraftLockedByMissilePatch
    {
        static void Postfix(Aircraft __instance,Missile missile)
        {
            if(__instance==null||missile==null)return;
            EasterRescueTelemetry.Missile(__instance,missile);
            if(WeaponPatchHelpers.IsLocalPlayerAircraft(__instance))
            {
                var fact=NativeEventFacts.Unit(RadioEventType.MissileThreat,missile,true);
                var threat=GameAdapter.ThreatFromMissile(__instance,missile);
                fact.BearingDeg=threat.BearingFromPlayerDeg;fact.DistanceM=threat.DistanceM;
                RadioEventBus.Enqueue(fact);
            }
            else if(WeaponPatchHelpers.IsFriendlyAiAircraft(__instance))RadioEventBus.Enqueue(NativeEventFacts.Unit(RadioEventType.FriendlyDefensiveCall,__instance));
        }
    }
}
