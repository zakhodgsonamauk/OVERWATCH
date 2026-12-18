using System;
using System.Linq;
using Overwatch.Comms;
using UnityEngine;

namespace Overwatch.Game
{
    internal sealed partial class GameAdapter : IGameAdapter
    {
        private static global::Aircraft _gearOwner;
        private static global::LandingGear[] _playerGear;
        private static readonly System.Reflection.FieldInfo GearContactField=typeof(global::LandingGear).GetField("contactCollider",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo GearCompressionField=typeof(global::LandingGear).GetField("compressionForce",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic);
        internal static bool WheelSupportEvidence(bool gearDown,bool active,bool contact,float force)=>gearDown&&active&&contact&&force>0&&!float.IsNaN(force)&&!float.IsInfinity(force);
        internal static bool HasWeightOnWheels(global::Aircraft aircraft){
            if(aircraft==null||!aircraft.gearDeployed||GearContactField==null||GearCompressionField==null)return false;
            try{
                if(_gearOwner!=aircraft||_playerGear==null){_gearOwner=aircraft;_playerGear=aircraft.GetComponentsInChildren<global::LandingGear>(true);}
                foreach(var gear in _playerGear)if(gear!=null&&gear.GetComponentInParent<global::Aircraft>()==aircraft&&WheelSupportEvidence(aircraft.gearDeployed,gear.isActiveAndEnabled,(GearContactField.GetValue(gear) as UnityEngine.Collider)!=null,(float)GearCompressionField.GetValue(gear)))return true;
            }catch(System.Exception){return false;}
            return false;
        }
        private static readonly System.Reflection.FieldInfo RunwayDirectionField=typeof(global::Airbase.Runway).GetField("CurrentlyOperatingReversed",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic);
        private static readonly System.Reflection.FieldInfo CrossingRunwaysField=typeof(global::Airbase.Runway).GetField("crossingRunways",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic);
        // 0.35 removed Runway.CrossingRunwaysInUse(); rebuilt from the (private) crossing list and the public LandingsInProgress().
        private static bool CrossingRunwaysInUse(global::Airbase.Runway strip)
        {
            if(strip==null||!(CrossingRunwaysField?.GetValue(strip) is System.Collections.Generic.IEnumerable<global::Airbase.Runway> crossing))return false;
            foreach(var other in crossing)if(other!=null&&other.LandingsInProgress())return true;
            return false;
        }
        private static readonly System.Collections.Generic.Dictionary<global::UnitDefinition,int> AircraftKinds=new System.Collections.Generic.Dictionary<global::UnitDefinition,int>();
        internal static bool HasRadarPayload(global::Aircraft aircraft)
        {
            // Inspect the actual fitted loadout, not the definition's available options,
            // the nose radar, or whether the pilot currently has radar switched on.
            var mounts=aircraft==null?null:aircraft.loadout?.mounts;
            if(mounts==null)return false;
            foreach(var mount in mounts)if(mount.WeaponMount!=null&&mount.WeaponMount.radar)return true;
            return false;
        }
        private static int AircraftKind(global::Aircraft a)
        {
            if(a==null||a.definition==null)return 0;
            if(AircraftKinds.TryGetValue(a.definition,out int kind))return kind;
            kind=((a.GetComponentInChildren<global::SwashRotor>(true)!=null||a.GetComponentInChildren<global::SoftBodyRotor>(true)!=null)?1:0)|(a.GetComponentInChildren<global::CargoDeploymentSystem>(true)!=null?2:0);
            AircraftKinds[a.definition]=kind;return kind;
        }
        private int _cachedMission;
        private bool _reportedTrafficFailure;
        private readonly System.Collections.Generic.List<global::Aircraft> _trafficAircraft =
            new System.Collections.Generic.List<global::Aircraft>();

        internal void ReportCompatibility(BepInEx.Logging.ManualLogSource log)
        {
            if (GearContactField == null || GearCompressionField == null)
                log.LogWarning("Landing-gear telemetry is unavailable on this game build.");
            if (RunwayDirectionField == null)
                log.LogWarning("Runway direction telemetry is unavailable. Tower will use native assignments when available.");
        }

        public bool TryBuildSnapshot(Snapshot snapshot)
        {
            snapshot.Clear();

            snapshot.Mode = ReadMode();
            snapshot.InMission = global::MissionManager.IsRunning &&
                                 MultiplayerRadioPolicy.MissionMode(snapshot.Mode);
            snapshot.Time = ReadMissionTime();
            snapshot.MissionInstanceId=global::MissionManager.i==null?0:global::MissionManager.i.GetInstanceID();
            int mission = snapshot.InMission ? snapshot.MissionInstanceId : 0;
            if (_cachedMission != mission)
            {
                _cachedMission = mission;
                _gearOwner = null;
                _playerGear = null;
                AircraftKinds.Clear();
                _reportedTrafficFailure = false;
            }
            NativeTowerIncidents.Begin(snapshot.InMission,snapshot.Time);
            NativeAirfieldRadioRelays.Begin(snapshot.InMission,snapshot.Time);
            snapshot.Units = global::PlayerSettings.unitSystem == global::PlayerSettings.UnitSystem.Imperial
                ? UnitsSystem.Imperial
                : UnitsSystem.Metric;

            if (!snapshot.InMission)
                return true;

            NativeTowerIncidents.Collect(snapshot.Time);
            global::FactionHQ localHq;
            global::GameManager.GetLocalHQ(out localHq);
            snapshot.LocalFactionInstanceId=localHq==null?0:localHq.GetInstanceID();
            StrategicDefenseTelemetry.Fill(snapshot,localHq);
            global::Aircraft aircraft;
            if (!global::GameManager.GetLocalAircraft(out aircraft) || aircraft == null)
            {FillUnits(snapshot,localHq);FillContacts(snapshot,localHq);FillRadarEmitters(snapshot,localHq);return true;}

            FillPlayer(snapshot, aircraft);
            FillFriendlyAirbases(snapshot, localHq,aircraft);
            FillRadioLocations(snapshot);
            LocationInventoryExport.Tick(snapshot);
            FillUnits(snapshot, localHq);
            NativeAirfieldRadioRelays.Collect(snapshot,localHq);
            foreach(var u in snapshot.UnitLifecycles)if(u.IsAircraft)snapshot.RadioRelays.Add(new RadioRelayInfo{Id=u.Id,Name=u.NativeName??u.ModelName,Position=u.Position,HeightM=Math.Max(50,u.Position.y),Friendly=u.IsFriendly,Operational=u.HasRadarPayload&&!u.Disabled&&!u.Grounded,Airborne=true});
            foreach(var u in snapshot.UnitLifecycles)if(RadioRelayPolicy.Naval(u))snapshot.RadioRelays.Add(new RadioRelayInfo{Id=u.Id,Name=u.NativeName??u.ModelName,Position=u.Position,HeightM=25,Friendly=u.IsFriendly,Operational=!u.Disabled,Naval=true});
            FillContacts(snapshot, localHq);
            FillRadarEmitters(snapshot, localHq);
            FillSelectedTarget(snapshot, aircraft);
            FillMissileThreats(snapshot, aircraft);
            FillObjectives(snapshot, localHq, aircraft);

            return true;
        }

        private static void FillObjectives(Snapshot snapshot,global::FactionHQ hq,global::Aircraft aircraft)
        {
            if(!global::MissionPosition.TryGetActiveObjectives(hq,out var active)||active==null)return;
            var origin=global::GlobalPositionExtensions.GlobalPosition(aircraft);
            foreach(var goal in active.Where(item=>item!=null&&!item.SavedObjective.Hidden&&!string.IsNullOrEmpty(item.SavedObjective.DisplayName)))
            {
                var record=new ObjectiveInfo();
                record.Name=goal.SavedObjective.DisplayName;
                record.DistanceM=float.MaxValue;
                if(global::MissionPosition.DistanceTo(goal,origin,out var resolved))
                {record.DistanceM=resolved.Distance;record.Position=ToGPos(resolved.Position);record.HasPosition=true;}
                snapshot.Objectives.Add(record);
            }
        }

        internal static uint PersistentId(global::Unit unit)
        {
            if (unit == null)
                return 0;

            uint id = unit.persistentID.Id;
            return MultiplayerRadioPolicy.UnitId(global::GameManager.gameState==global::GameState.Multiplayer,id,unit.GetInstanceID());
        }

        internal static string DisplayName(global::Unit unit) => unit==null?"unknown":new[]{unit.definition?.unitName,unit.unitName,unit.name}.FirstOrDefault(name=>!string.IsNullOrEmpty(name))??"unknown";

        internal static string RadioName(global::Unit unit)
        {
            if (unit != null) { string assigned = FriendlyTacticalRegistry.Current.AirCallsign(PersistentId(unit)); if (assigned != null) return assigned; }
            if (unit != null && !string.IsNullOrWhiteSpace(unit.unitName))
                return unit.unitName;

            return DisplayName(unit);
        }

        internal static string BogeyName(global::Unit unit) => string.IsNullOrEmpty(unit?.definition?.bogeyName)?DisplayName(unit):unit.definition.bogeyName;

        internal static GPos PositionOf(global::Unit unit)
        {
            return ToGPos(global::GlobalPositionExtensions.GlobalPosition(unit));
        }

        internal static float HeadingOf(Transform transform)
        {
            return transform != null ? NormalizeHeading(transform.eulerAngles.y) : 0f;
        }

        internal static MissileThreat ThreatFromMissile(global::Aircraft aircraft,global::Missile missile)
        {
            var report=new MissileThreat();
            report.Id=PersistentId(missile);
            report.Position=PositionOf(missile);
            var pilot=PositionOf(aircraft);
            report.DistanceM=GPos.Distance(report.Position,pilot);
            report.BearingFromPlayerDeg=GPos.Bearing(pilot,report.Position);
            return report;
        }

        /// <summary>Short loadout summary for the plug-in picture; null when it cannot be read.</summary>
        private static string ReadWeapons(global::Aircraft aircraft)
        {
            try
            {
                var entries=new System.Collections.Generic.List<Overwatch.Api.WeaponSummary.Entry>();
                foreach(var station in aircraft.weaponStations)
                {
                    var info=station?.WeaponInfo;
                    if(info==null||station.Cargo||info.hideInDisplay)continue;
                    string name=string.IsNullOrEmpty(info.shortName)?info.weaponName:info.shortName;
                    entries.Add(new Overwatch.Api.WeaponSummary.Entry{Name=name,Count=station.Ammo,Gun=info.gun});
                }
                return Overwatch.Api.WeaponSummary.Build(entries);
            }
            catch(System.Exception){return null;}
        }

        private static void FillPlayer(Snapshot snapshot,global::Aircraft aircraft) => snapshot.Player=ReadPlayer(aircraft);

        internal static PlayerState ReadPlayer(global::Aircraft aircraft)
        {
            if(aircraft==null)return default;
            var result=new PlayerState();
            var parameters=aircraft.GetAircraftParameters();
            result.Valid=true;result.AircraftInstanceId=aircraft.GetInstanceID();result.AircraftName=DisplayName(aircraft);
            result.Position=PositionOf(aircraft);result.AltitudeMslM=result.Position.y;result.AltitudeAglM=aircraft.radarAlt;
            result.Velocity=aircraft.rb==null?Vector3.zero:aircraft.rb.velocity;result.SpeedMs=aircraft.speed;result.HeadingDeg=HeadingOf(aircraft.transform);
            result.GearDown=aircraft.gearDeployed;result.FuelFraction=SafeFuelLevel(aircraft);
            result.Destroyed=aircraft.disabled||aircraft.unitState==global::Unit.UnitState.Destroyed;result.Ejected=aircraft.HasEjected();
            result.Grounded=aircraft.IsLanded()||HasWeightOnWheels(aircraft)||(result.GearDown&&result.AltitudeAglM<2&&result.SpeedMs<45);
            result.Weapons=ReadWeapons(aircraft);
            result.VerticalOperationsSupported=parameters!=null&&parameters.verticalLanding;
            result.RunwayProceduresSupported=parameters!=null&&!parameters.verticalLanding;
            result.ConventionalVtolDepartureSupported=result.VerticalOperationsSupported&&TowerDepartureModePolicy.SupportsBoth(aircraft.definition?.jsonKey);
            return result;
        }

        private void FillFriendlyAirbases(Snapshot snapshot,global::FactionHQ localHq,global::Aircraft playerAircraft)
        {
            if(localHq==null)return;
            _trafficAircraft.Clear();
            var registry=global::UnitRegistry.allUnits;
            if(registry!=null)_trafficAircraft.AddRange(registry.OfType<global::Aircraft>().Where(aircraft=>aircraft!=playerAircraft&&!aircraft.disabled));
            try
            {
                foreach(var field in localHq.GetAirbases())
                    if(field!=null&&!field.disabled&&field.CurrentHQ==localHq)snapshot.FriendlyAirbases.Add(DescribeAirfield(field,playerAircraft,snapshot.Player));
            }
            finally{_trafficAircraft.Clear();}
        }

        AirbaseInfo DescribeAirfield(global::Airbase field,global::Aircraft player,PlayerState pilot)
        {
            var strips=new System.Collections.Generic.List<RunwayInfo>();
            bool ski=false,arrestor=false;
            bool assigned=NativeTowerTelemetry.TryAssigned(field,player,out var assignment,out bool landing,out bool ready);
            if(field.runways!=null)
                for(int index=0;index<field.runways.Length;++index)
                {
                    var strip=field.runways[index];if(strip==null)continue;
                    ski|=strip.SkiJump;arrestor|=strip.Arrestor;
                    bool native=assigned&&assignment.Runway==strip;
                    if(strip.Start==null||strip.End==null||!native&&RunwayDirectionField==null)continue;
                    bool reverse=native?assignment.Reverse:(bool)RunwayDirectionField.GetValue(strip);
                    strips.Add(DescribeRunway(strip,index,reverse,native,landing,ready,player));
                }
            var pads=new System.Collections.Generic.List<LandingPadInfo>();
            if(field.verticalLandingPoints!=null)
                for(int index=0;index<field.verticalLandingPoints.Length;++index)
                {
                    var point=field.verticalLandingPoints[index];if(point?.point==null)continue;
                    var pad=new LandingPadInfo();pad.Index=index;pad.Position=ToGPos(global::GlobalPositionExtensions.GlobalPosition(point.point));pad.RadiusM=Math.Max(3,point.size*.5f);
                    try
                    {
                        var queue=point.GetLandingQueue();pad.Assigned=queue?.Contains(player)==true;
                        pad.FirstInQueue=queue!=null&&queue.Count>0&&queue.Peek()==player;pad.Occupied=point.IsOccupied(player);pad.Available=point.IsAvailable();pad.TrafficKnown=global::UnitRegistry.allUnits!=null;
                    }
                    catch(Exception){pad.TrafficKnown=false;}
                    pads.Add(pad);
                }
            var airfield=new AirbaseInfo();airfield.InternalName=field.name;airfield.InstanceId=field.GetInstanceID();
            airfield.Name=RadioLocation.Name(field.SavedAirbase?.DisplayName,field.name)??"unnamed airfield";
            airfield.Position=ToGPos(global::GlobalPositionExtensions.GlobalPosition(field.center!=null?field.center:field.transform));
            airfield.RadiusM=field.GetRadius();airfield.IsCarrier=CarrierCommsPolicy.IsCarrierAirbase(field.AttachedAirbase,ski,arrestor);
            airfield.Runways=strips.ToArray();airfield.LandingPads=pads.ToArray();airfield.RunwayHeadingDeg=float.NaN;
            int chosen=TowerRunwaySelection.Select(airfield.Runways,pilot);
            if(chosen>=0){airfield.RunwayHeadingDeg=airfield.Runways[chosen].HeadingDeg;airfield.RunwayName=airfield.Runways[chosen].Name;}
            return airfield;
        }

        RunwayInfo DescribeRunway(global::Airbase.Runway strip,int index,bool reverse,bool assigned,bool landing,bool ready,global::Aircraft player)
        {
            var result=new RunwayInfo();var direction=strip.GetDirection(reverse);
            result.Index=index;result.Name=strip.GetName(reverse);result.OperatingReversed=reverse;
            result.HeadingDeg=NormalizeHeading((float)(Math.Atan2(direction.x,direction.z)*180/Math.PI));
            result.Start=ToGPos(global::GlobalPositionExtensions.GlobalPosition(reverse?strip.End:strip.Start));
            result.End=ToGPos(global::GlobalPositionExtensions.GlobalPosition(reverse?strip.Start:strip.End));
            result.Takeoff=strip.Takeoff&&NativeRunwaySuitable(player,strip,false);result.Landing=strip.Landing&&NativeRunwaySuitable(player,strip,true);
            result.NativeAssigned=assigned;result.NativeLandingClearance=assigned&&landing;result.NativeDepartureReady=assigned&&ready;
            try
            {
                result.PlayerOnRunway=strip.AircraftOnRunway(player);
                result.PlayerOnFinal=strip.AircraftOnApproach(player,5556,true)&&Vector3.Dot(player.transform.forward,direction)>.866f;
                result.TrafficConflict=strip.OtherAircraftUsingRunway(player)||CrossingRunwaysInUse(strip)||_trafficAircraft.Any(traffic=>strip.AircraftOnRunway(traffic));
                result.TrafficKnown=global::UnitRegistry.allUnits!=null;
            }
            catch(Exception failure)
            {
                if(!_reportedTrafficFailure){_reportedTrafficFailure=true;Plugin.Log?.LogWarning("Runway occupancy is unavailable: "+failure.GetType().Name);}
            }
            return result;
        }

        private static void FillRadioLocations(Snapshot snapshot)
        {
            var all=global::MissionManager.GetAllAirbase();if(all==null)return;
            foreach(var pair in all)
            {
                var airbase=pair.Value;if(airbase==null||airbase.AttachedAirbase)continue;
                string name=RadioLocation.Name(airbase.SavedAirbase==null?null:airbase.SavedAirbase.DisplayName,airbase.name);
                if(string.IsNullOrWhiteSpace(name))continue;
                Transform center=airbase.center!=null?airbase.center:airbase.transform;
                snapshot.RadioLocations.Add(new AirbaseInfo{InstanceId=airbase.GetInstanceID(),Name=name,InternalName=pair.Key,
                    Position=ToGPos(global::GlobalPositionExtensions.GlobalPosition(center)),RadiusM=airbase.GetRadius()});
            }
        }
        private static string RelayLocationName(Snapshot snapshot, global::Unit unit)
        {
            string name = unit.unitName ?? DisplayName(unit); float nearest = 5000;
            foreach (var field in snapshot.FriendlyAirbases) {
                float distance = GPos.Distance2D(PositionOf(unit), field.Position);
                if (distance < nearest) { nearest = distance; name = field.Name + " Relay"; }
            }
            return name;
        }
        private static void FillUnits(Snapshot snapshot,global::FactionHQ localHq)
        {
            var registry=global::UnitRegistry.allUnits;
            if(registry==null)return;
            foreach(var unit in registry)
            {
                if(unit==null)continue;
                NavalNativeTelemetry.Observe(unit,snapshot.Time);NativeTowerIncidents.ObserveMissile(unit,snapshot.Time);
                var record=DescribeLifecycle(unit,localHq);
                snapshot.UnitLifecycles.Add(record);
                if(unit is global::Building&&unit.definition is global::BuildingDefinition radar&&radar.buildingType==global::BuildingType.RDR)
                {
                    var relay=new RadioRelayInfo();relay.Id=record.Id;relay.Name=RelayLocationName(snapshot,unit);
                    relay.Position=record.Position;relay.HeightM=Math.Max(5,radar.height);relay.Friendly=record.IsFriendly;relay.Operational=!record.Disabled;
                    snapshot.RadioRelays.Add(relay);
                }
            }
            snapshot.HasUnitSnapshot=true;
        }

        static UnitLifecycleInfo DescribeLifecycle(global::Unit unit,global::FactionHQ local)
        {
            var fact=new UnitLifecycleInfo();var definition=unit.definition;var aircraft=unit as global::Aircraft;
            fact.Id=PersistentId(unit);fact.IsFriendly=local!=null&&unit.NetworkHQ==local;
            fact.HasMovementGoal=NativeMovementGoal.Try(unit,out var destination);fact.MovementGoal=destination;
            fact.HasHeading=unit.transform!=null;fact.HeadingDeg=HeadingOf(unit.transform);
            fact.NativeName=unit.unitName;fact.ModelName=DisplayName(unit);fact.DisplayName=RadioName(unit);
            fact.Position=PositionOf(unit);fact.Velocity=unit.rb==null?Vector3.zero:unit.rb.velocity;
            fact.IsShip=unit is global::Ship;fact.IsBuilding=unit is global::Building;fact.IsAircraft=aircraft!=null;
            fact.IsGroundVehicle=unit is global::GroundVehicle;fact.IsMissile=unit is global::Missile;
            fact.Disabled=unit.disabled||unit.unitState==global::Unit.UnitState.Destroyed;
            fact.IsPlayer=MultiplayerRadioPolicy.HumanAircraft(global::GameManager.IsLocalAircraft(unit),WeaponPatchHelpers.HasHumanPilot(aircraft));
            fact.Grounded=fact.IsFriendly&&aircraft!=null&&BattlefieldGrounded(aircraft);
            int kind=AircraftKind(aircraft);fact.IsHelicopter=(kind&1)!=0;fact.IsCargoAircraft=(kind&2)!=0;fact.HasRadarPayload=HasRadarPayload(aircraft);
            if(definition!=null)
            {
                fact.TypeCode=definition.code;fact.DefinitionKey=definition.jsonKey;fact.LengthM=definition.length;
                fact.AntiAir=definition.roleIdentity.antiAir;fact.AntiSurface=definition.roleIdentity.antiSurface;
            }
            bool special=fact.IsFriendly&&aircraft!=null&&EasterConversation.IsSpecial(FriendlyTacticalRegistry.Current.AirCallsign(fact.Id));
            fact.PilotEjected=special&&aircraft.HasEjected();fact.CameoAirborne=special&&aircraft.radarAlt>8&&!aircraft.IsLanded();
            fact.CameoFallingOnFire=fact.CameoAirborne&&unit.rb!=null&&fact.Velocity.y< -18&&HasAircraftFire(aircraft);
            return fact;
        }

        private static readonly System.Reflection.FieldInfo FuelTankOnFire =
            HarmonyLib.AccessTools.Field(typeof(global::FuelTank), "onFire");

        private static bool HasAircraftFire(global::Aircraft aircraft)
        {
            var tanks = aircraft.GetFuelTanks();
            if (tanks != null && FuelTankOnFire != null)
                foreach (var tank in tanks)
                    if (tank != null && FuelTankOnFire.GetValue(tank) is bool burning && burning) return true;
            foreach (var part in aircraft.GetComponentsInChildren<global::UnitPart>())
                if (part != null && !part.IsDetached() && NavalNativeTelemetry.HasLiveFire(part)) return true;
            return false;
        }

        private static bool BattlefieldGrounded(global::Aircraft aircraft) => Plugin.Cfg?.BattlefieldChatter.Value==true&&aircraft!=null&&(aircraft.IsLanded()||aircraft.gearDeployed&&aircraft.radarAlt<2&&aircraft.speed<45);

        private static void FillContacts(Snapshot snapshot,global::FactionHQ localHq)
        {
            if(localHq?.trackingDatabase==null)return;
            foreach(var track in localHq.trackingDatabase.Values)
            {
                if(track==null||!track.Observed()||!track.TryGetUnit(out var unit)||!EligibleEnemy(unit,localHq))continue;
                snapshot.Contacts.Add(ContactFromUnit(unit,PersistentId(unit),ToGPos(track.GetPosition()),true,track.lastSpottedTime));
            }
        }

        static bool EligibleEnemy(global::Unit unit,global::FactionHQ localHq) => unit!=null&&!unit.disabled&&!(unit is global::Missile)&&unit.NetworkHQ!=null&&unit.NetworkHQ!=localHq&&!global::GameManager.IsLocalAircraft(unit);

        private static void FillRadarEmitters(Snapshot snapshot, global::FactionHQ localHq)
        {
            var registry = global::UnitRegistry.allUnits;
            if (registry == null || localHq == null) return;
            foreach (var source in registry)
            {
                try
                {
                    if (!TrySurfaceEmitter(source, localHq, out var emitter)) continue;
                    snapshot.RadarEmitters.Add(emitter);
                }
                catch (System.Exception) { /* Native destruction may invalidate one entry. */ }
            }
        }
        private static bool TrySurfaceEmitter(global::Unit source, global::FactionHQ friendly, out RadarEmitterInfo emitter)
        {
            emitter = default(RadarEmitterInfo);
            if (source == null || source.disabled || source is global::Aircraft || source is global::Missile) return false;
            var faction = source.NetworkHQ;
            if (faction == null || faction == friendly || !source.HasRadarEmission()) return false;
            emitter.Position = PositionOf(source);
            emitter.DisplayName = RadioName(source);
            emitter.Id = PersistentId(source);
            return true;
        }

        private static void FillSelectedTarget(Snapshot snapshot,global::Aircraft aircraft)
        {
            var selected=aircraft.weaponManager?.GetTargetList()?.LastOrDefault(unit=>unit!=null&&!unit.disabled);
            if(selected==null)return;
            var contact=ContactFromUnit(selected,PersistentId(selected),PositionOf(selected),true,snapshot.Time);
            snapshot.SelectedTarget=contact;snapshot.HasSelectedTarget=true;
            if(EligibleEnemy(selected,aircraft.NetworkHQ)&&!snapshot.Contacts.Any(c=>c.Id==contact.Id))snapshot.Contacts.Add(contact);
        }

        private static void FillMissileThreats(Snapshot snapshot,global::Aircraft aircraft)
        {
            var incoming=aircraft.GetMissileWarningSystem()?.knownMissiles;
            if(incoming!=null)snapshot.MissileThreats.AddRange(incoming.Where(m=>m!=null&&!m.disabled).Select(m=>ThreatFromMissile(aircraft,m)));
        }

        private static ContactInfo ContactFromUnit(global::Unit unit,uint id,GPos position,bool observed,float lastSpottedTime)
        {
            var record=new ContactInfo();
            record.Id=id==0?PersistentId(unit):id;record.Position=position;
            record.Observed=observed;record.LastSpottedTime=lastSpottedTime;
            record.DisplayName=DisplayName(unit);record.BogeyName=BogeyName(unit);
            record.IsAircraft=unit is global::Aircraft;record.IsMissile=unit is global::Missile;
            record.IsAirDefense=unit.definition!=null&&unit.definition.roleIdentity.antiAir>.1f;
            record.AltitudeMslM=position.y;record.HeadingDeg=HeadingOf(unit.transform);
            record.Velocity=unit.rb==null?Vector3.zero:unit.rb.velocity;
            return record;
        }

        internal static GPos ToGPos(global::GlobalPosition pos)
        {
            return new GPos(pos.x, pos.y, pos.z);
        }

        private static GameMode ReadMode()
        {
            switch (global::GameManager.gameState)
            {
                case global::GameState.SinglePlayer:
                    return GameMode.SinglePlayerOrHost;

                case global::GameState.Multiplayer:
                    global::NuclearOption.Networking.Player player;
                    bool known=global::GameManager.GetLocalPlayer<global::NuclearOption.Networking.Player>(out player)&&player!=null;
                    return MultiplayerRadioPolicy.MultiplayerMode(known,known&&player.IsHostPlayer);

                case global::GameState.Editor:
                    return GameMode.Editor;

                default:
                    return GameMode.Menu;
            }
        }

        internal static float NativeRadioTime()=>ReadMissionTime();

        internal static float ReadMissionTime()
        {
            try
            {
                return global::MissionManager.i != null ? global::MissionManager.i.MissionTime : Time.timeSinceLevelLoad;
            }
            catch
            {
                return Time.timeSinceLevelLoad;
            }
        }

        private static float SafeFuelLevel(global::Aircraft aircraft)
        {
            try { return Mathf.Clamp01(aircraft.GetFuelLevel()); }
            catch { return 1f; }
        }

        private static float NormalizeHeading(float heading)
        {
            heading %= 360f;
            return heading < 0f ? heading + 360f : heading;
        }
    }
}
