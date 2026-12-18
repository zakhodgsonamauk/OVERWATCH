using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
namespace Overwatch.Game {
 // Observe the player's existing runway assignment. Never register/dequeue AI here.
 internal static class NativeTowerTelemetry {
  static readonly FieldInfo BaseField=Field("nearestAirbase"),UsageField=Field("runwayUsage"),LandingField=Field("landing"),ReadyField=Field("reachedRunway");
  // 0.35 3D HUD mode: PhysicalAirbaseOverlay keeps the same assignment fields (decompiled lines 41-49).
  static readonly FieldInfo PBaseField=Field("nearestAirbase",typeof(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay)),PUsageField=Field("runwayUsage",typeof(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay)),PLandingField=Field("landing",typeof(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay)),PReadyField=Field("reachedRunway",typeof(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay));
  static FieldInfo Field(string name,System.Type owner=null)=>(owner??typeof(AirbaseOverlay)).GetField(name,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
  static int _aircraft;static float _at=-100;static Airbase _base;static Airbase.Runway.RunwayUsage? _usage;static bool _landing,_ready;
  internal static void Invalidate(){_aircraft=0;_usage=null;_landing=_ready=false;}
  internal static void Capture(AirbaseOverlay overlay)=>Capture((object)overlay,BaseField,UsageField,LandingField,ReadyField);
  internal static void Capture(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay overlay)=>Capture((object)overlay,PBaseField,PUsageField,PLandingField,PReadyField);
  static void Capture(object overlay,FieldInfo BaseField,FieldInfo UsageField,FieldInfo LandingField,FieldInfo ReadyField){
   if(BaseField==null||UsageField==null||LandingField==null||ReadyField==null)return;
   if(!GameManager.GetLocalAircraft(out Aircraft aircraft)||aircraft==null){_aircraft=0;_usage=null;return;}
   _aircraft=aircraft.GetInstanceID();_base=BaseField.GetValue(overlay) as Airbase;
   _usage=(Airbase.Runway.RunwayUsage?)UsageField.GetValue(overlay);
   _landing=(bool)LandingField.GetValue(overlay);_ready=(bool)ReadyField.GetValue(overlay);_at=Time.timeSinceLevelLoad;
  }
  internal static bool TryAssigned(Airbase airbase,Aircraft aircraft,out Airbase.Runway.RunwayUsage usage,out bool landing,out bool ready){
   usage=default;landing=ready=false;float age=Time.timeSinceLevelLoad-_at;
   if(aircraft==null||_aircraft!=aircraft.GetInstanceID()||_base!=airbase||age<0||age>2||!_usage.HasValue)return false;
   usage=_usage.Value;landing=_landing;ready=_ready;return usage.Runway!=null;
  }
 }
 [HarmonyPatch(typeof(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay),"UpdateNearestAirbase")]
 internal static class NativeTowerTelemetryPhysicalPatch {
  static bool _warned;
  static void Postfix(NuclearOption.PhysicalHUD.PhysicalAirbaseOverlay __instance){try{NativeTowerTelemetry.Capture(__instance);}catch(Exception e){NativeTowerTelemetry.Invalidate();if(!_warned){_warned=true;Plugin.Log?.LogDebug("Tower telemetry (3D HUD) unavailable: "+e.Message);}}}
 }
 [HarmonyPatch(typeof(AirbaseOverlay),"UpdateNearestAirbase")]
 internal static class NativeTowerTelemetryPatch {
  static bool _warned;
  static void Postfix(AirbaseOverlay __instance){try{NativeTowerTelemetry.Capture(__instance);}catch(Exception e){NativeTowerTelemetry.Invalidate();if(!_warned){_warned=true;Plugin.Log?.LogDebug("Tower telemetry unavailable: "+e.Message);}}}
 }
}
