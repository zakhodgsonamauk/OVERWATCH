using System;using System.Reflection;using System.Collections.Generic;using HarmonyLib;using Overwatch.Comms;
namespace Overwatch.Game{
 internal static partial class NavalNativeTelemetry{
  private static readonly PropertyInfo MissileOwner=AccessTools.Property(typeof(Missile),"owner");
  private static readonly FieldInfo OriginalBuoyancy=AccessTools.Field(typeof(ShipPart),"originalDisplacement"),CurrentBuoyancy=AccessTools.Field(typeof(ShipPart),"displacement"),LeakRate=AccessTools.Field(typeof(ShipPart),"leakRate"),PartHeight=AccessTools.Field(typeof(ShipPart),"height"),ControlActive=AccessTools.Field(typeof(ShipPart),"damageControlActive"),ControlAvailable=AccessTools.Field(typeof(Ship),"damageControlAvailable"),HostedParticles=AccessTools.Field(typeof(UnitPart),"hostedParticles"),FireDamage=AccessTools.Field(typeof(DamageParticles),"fireDamage"),FireLifetime=AccessTools.Field(typeof(DamageParticles),"fireLifetime"),FireAge=AccessTools.Field(typeof(DamageParticles),"time"),FireParent=AccessTools.Field(typeof(DamageParticles),"unitPart");
  private static float Value(FieldInfo field,object value){if(field==null||value==null)return float.NaN;object raw=field.GetValue(value);return raw is float f?f:float.NaN;}
  private static bool Flag(FieldInfo field,object value)=>field!=null&&field.GetValue(value) is bool b&&b;
  internal static bool HasLiveFire(UnitPart part){
   if(part==null||!(HostedParticles?.GetValue(part) is IList<DamageParticles> effects))return false;
   foreach(var effect in effects)
    if(effect!=null&&effect.gameObject.activeInHierarchy&&FireParent?.GetValue(effect)==part&&
       Value(FireDamage,effect)>0&&Value(FireLifetime,effect)>0&&Value(FireAge,effect)<=Value(FireLifetime,effect))return true;
   return false;
  }
  internal static Unit OwnerOf(Missile missile)=>missile==null?null:MissileOwner?.GetValue(missile,null) as Unit;
  internal static void DamageHit(Unit victim,Unit dealer,float amount){
   if(!(victim is Ship)||!Friendly(victim)||victim.disabled||float.IsNaN(amount)||float.IsInfinity(amount)||amount<=0)return;
   var context=NavalMissileDamageContext.Current;uint projectile=context.Projectile;Unit source=dealer;
   if(dealer is Missile missile){projectile=GameAdapter.PersistentId(missile);source=OwnerOf(missile);}
   uint id=GameAdapter.PersistentId(victim);float now=GameAdapter.NativeRadioTime();
   if(projectile!=0&&NavalEvidence.Current.MissileDamage(id,projectile,now,amount))Plugin.Log?.LogInfo("Confirmed naval missile damage: ship="+id+"; projectile="+projectile+"; dealer="+(source==null?context.Owner:GameAdapter.PersistentId(source)));
   if(source!=null&&!(source is Missile))Attack(victim,source,true);
  }
  private static void ObserveDamageConditions(Ship ship,uint id,float now){
   if(!(AllParts?.GetValue(ship) is IList<ShipPart> parts)||OriginalBuoyancy==null||CurrentBuoyancy==null||LeakRate==null||PartHeight==null)return;
   double original=0,current=0;bool fire=false,flood=false,control=false;int burning=0;
   foreach(var part in parts){if(part==null||part.IsDetached())continue;float a=Value(OriginalBuoyancy,part),b=Value(CurrentBuoyancy,part),leak=Value(LeakRate,part),height=Value(PartHeight,part);
    if(a>0&&!float.IsInfinity(a)&&!float.IsNaN(b)&&!float.IsInfinity(b)){original+=a;current+=Math.Max(0,Math.Min(a,b));if(leak>0&&b<a*.999f&&part.transform.position.y-height<Datum.LocalSeaY)flood=true;}
    control|=Flag(ControlActive,part)&&Value(ControlAvailable,ship)>0&&!ship.disabled;
    if(HasLiveFire(part)){burning++;fire=true;}
   }
   if(original<=0)return;var facts=NavalEvidence.Current;bool changed=!facts.Ships.TryGetValue(id,out var before)||!before.ConditionKnown||before.FirePresent!=fire||before.Flooding!=flood||before.DamageControl!=control;
   facts.Condition(id,now,fire,flood,control,(float)(current/original),burning,Value(ControlAvailable,ship));
   if(changed&&(fire||flood))Plugin.Log?.LogInfo("Naval damage observation: ship="+id+"; liveFire="+fire+"; flooding="+flood+"; damageControl="+control+"; buoyancy="+((float)(current/original)).ToString("0.00"));
  }
 }
 // BlastFrag runs after the physics-frame await; its explicit missile ID survives that await.
 [HarmonyPatch(typeof(DamageEffects),"BlastFrag")]
 internal static class NavalBlastDamageScopePatch{
  private static void Prefix(PersistentID dealerID,PersistentID missileID,out NavalMissileDamageContext.State __state){var current=NavalMissileDamageContext.Current;__state=NavalMissileDamageContext.Enter(missileID.Id!=0?missileID.Id:current.Projectile,dealerID.Id);}
  private static Exception Finalizer(Exception __exception,NavalMissileDamageContext.State __state){NavalMissileDamageContext.Restore(__state);return __exception;}
 }
 [HarmonyPatch(typeof(Missile),"PenetrateObject")]
 internal static class NavalPierceDamageScopePatch{
  private static void Prefix(Missile __instance,out NavalMissileDamageContext.State __state){var owner=NavalNativeTelemetry.OwnerOf(__instance);__state=NavalMissileDamageContext.Enter(GameAdapter.PersistentId(__instance),GameAdapter.PersistentId(owner));}
  private static Exception Finalizer(Exception __exception,NavalMissileDamageContext.State __state){NavalMissileDamageContext.Restore(__state);return __exception;}
 }
}
