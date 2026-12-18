using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Overwatch.Comms;

namespace Overwatch.Game {
 internal static partial class NavalNativeTelemetry {
  internal sealed class SupplyProbe {
   internal Ship Ship;internal Unit Source;
   internal readonly List<int> Indices=new List<int>(),Before=new List<int>(),Full=new List<int>();
   internal readonly List<WeaponInfo> Types=new List<WeaponInfo>();
  }
  internal static SupplyProbe BeforeSupply(Unit receiver,RearmEventArgs args) {
   if(!(receiver is Ship ship)||!Friendly(ship)||ship.disabled||args.Stations==null||ship.weaponStations==null||args.Stations.Length!=ship.weaponStations.Count)return null;
   var probe=new SupplyProbe{Ship=ship,Source=args.Rearmer};
   for(int i=0;i<args.Stations.Length;i++)if(args.Stations[i]>0) {
    var station=ship.weaponStations[i];if(station==null||station.WeaponInfo==null||AmmoClass(station.WeaponInfo)<0)continue;
    int before=station.GetAmmoTotal();if(before<0||station.FullAmmo<=0||before>station.FullAmmo)continue;
    probe.Indices.Add(i);probe.Before.Add(before);probe.Full.Add(station.FullAmmo);probe.Types.Add(station.WeaponInfo);
   }
   return probe.Indices.Count==0?null:probe;
  }
  internal static void AfterSupply(SupplyProbe probe) {
   if(probe?.Ship==null||probe.Ship.disabled||probe.Ship.weaponStations==null)return;
   long gained=0;
   for(int n=0;n<probe.Indices.Count;n++) {
    int i=probe.Indices[n];if(i>=probe.Ship.weaponStations.Count)return;
    var station=probe.Ship.weaponStations[i];if(station==null||station.WeaponInfo!=probe.Types[n]||station.FullAmmo!=probe.Full[n])return;
    int after=station.GetAmmoTotal();if(after<0||after>station.FullAmmo)return;gained+=Math.Max(0,after-probe.Before[n]);
   }
   if(gained>0)SupplyReceipt(probe.Ship,probe.Source,gained,false);
  }
  internal static void SupplyReceipt(Ship ship,Unit source,float gained,bool stores) {
   if(ship==null||ship.disabled||!Friendly(ship)||gained<=0||float.IsNaN(gained)||float.IsInfinity(gained))return;
   float now=GameAdapter.NativeRadioTime();uint id=GameAdapter.PersistentId(ship),sourceId=source==null?0:GameAdapter.PersistentId(source);
   NavalEvidence.Current.Observe(id,now,GameAdapter.PositionOf(ship),Damage(ship),false,false);
   if(!NavalEvidence.Current.SupplyReceived(id,sourceId,now,gained,stores))return;
   string name=FriendlyTacticalRegistry.Current.AirCallsign(id)??GameAdapter.DisplayName(ship);
   Plugin.Log?.LogInfo("Native naval supply received: recipient="+name+" id="+id+" source="+sourceId+" quantity="+gained.ToString(System.Globalization.CultureInfo.InvariantCulture)+" kind="+(stores?"supply stores":"ammunition")+"; verified actual increase.");
  }
 }
 [HarmonyPatch]
 internal static class NavalAmmoDeliveryPatch {
  internal static IEnumerable<MethodBase> TargetMethods() {
   foreach(var method in typeof(Unit).GetMethods(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)) {
    var p=method.GetParameters();if(method.Name.StartsWith("UserCode_RpcRearm_",StringComparison.Ordinal)&&p.Length==1&&p[0].ParameterType==typeof(RearmEventArgs))yield return method;
   }
  }
  static void Prefix(Unit __instance,RearmEventArgs args,out NavalNativeTelemetry.SupplyProbe __state){__state=null;try{__state=NavalNativeTelemetry.BeforeSupply(__instance,args);}catch(Exception e){Plugin.Log?.LogWarning("Naval supply observation skipped; native rearm retained: "+e.Message);}}
  static void Postfix(NavalNativeTelemetry.SupplyProbe __state){try{NavalNativeTelemetry.AfterSupply(__state);}catch(Exception e){Plugin.Log?.LogWarning("Naval supply receipt unavailable; native rearm retained: "+e.Message);}}
 }
 [HarmonyPatch(typeof(Rearmer),"RefillOtherRearmer")]
 internal static class NavalStoresDeliveryPatch {
  static void Prefix(Rearmer toRearmer,out float __state){__state=toRearmer==null?float.NaN:toRearmer.Capacity;}
  static void Postfix(Rearmer __instance,Rearmer toRearmer,float __state){try{if(toRearmer!=null&&toRearmer.attachedUnit is Ship ship)NavalNativeTelemetry.SupplyReceipt(ship,__instance.attachedUnit,toRearmer.Capacity-__state,true);}catch(Exception e){Plugin.Log?.LogWarning("Naval stores receipt unavailable; native delivery retained: "+e.Message);}}
 }
}
