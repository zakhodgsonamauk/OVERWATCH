using System;
using System.Collections.Generic;
using UnityEngine;

namespace Overwatch.Game
{
    /// <summary>Absolute world position (floating-origin safe). Mirrors the game's GlobalPosition
    /// without leaking the game type outside the adapter.</summary>
    public struct GPos
    {
        public float x, y, z;

        public GPos(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }

        public static float Distance(in GPos a,in GPos b) => Length(a,b,true);

        public static float Distance2D(in GPos a,in GPos b) => Length(a,b,false);

        static float Length(GPos origin,GPos destination,bool vertical)
        {
            double east=(double)destination.x-origin.x,north=(double)destination.z-origin.z,height=vertical?(double)destination.y-origin.y:0;
            return (float)Math.Sqrt(east*east+north*north+height*height);
        }

        /// <summary>Compass bearing (deg, 0..360, 0 = +Z/north) from a to b.</summary>
        public static float Bearing(in GPos a,in GPos b) => (float)((Math.Atan2((double)b.x-a.x,(double)b.z-a.z)*180/Math.PI+360)%360);
    }

    public enum UnitsSystem { Metric, Imperial }

    public enum GameMode { Menu, SinglePlayerOrHost, MultiplayerClient, Editor, MultiplayerHost }

    public struct PlayerState
    {
        public bool Valid;
        public int AircraftInstanceId;   // changes on respawn / new airframe
        public string AircraftName;      // display name
        public GPos Position;
        public Vector3 Velocity;
        public float HeadingDeg;         // nose heading
        public float SpeedMs;            // TAS m/s
        public float AltitudeMslM;
        public float AltitudeAglM;
        public bool GearDown;
        public bool Grounded;            // gear down + ~0 AGL (debounced by detectors, raw here)
        public float FuelFraction;       // 0..1
        public string Weapons;           // short loadout summary, e.g. "2x AAM-36, gun 400"; null when unknown
        public bool Ejected;
        public bool Destroyed;
        public bool VerticalOperationsSupported;
        public bool ConventionalVtolDepartureSupported;
        public bool RunwayProceduresSupported; // fixed-wing native runway approach, not VTOL/deck recovery
    }

    public struct ContactInfo
    {
        public uint Id;
        public string DisplayName;       // e.g. "FS-20B Vortex"
        public string BogeyName;         // generic name for radio use
        public GPos Position;
        public Vector3 Velocity;
        public float HeadingDeg;
        public float AltitudeMslM;
        public bool IsAircraft;
        public bool IsMissile;
        public bool IsAirDefense;
        public bool Observed;            // currently spotted vs stale track
        public float LastSpottedTime;
    }

    public struct RunwayInfo
    {
        public int Index;
        public string Name;
        public GPos Start,End;
        public float HeadingDeg;
        public bool Takeoff,Landing,OperatingReversed;
        public bool TrafficKnown,TrafficConflict,PlayerOnRunway,PlayerOnFinal;
        public bool NativeAssigned,NativeLandingClearance,NativeDepartureReady;
        public bool QueueRequired,QueueKnown,QueueLineUp,QueueTakeoff,QueueLand;
        public int QueuePosition,QueueAheadSlot;
    }

    public struct LandingPadInfo { public int Index; public GPos Position; public float RadiusM; public bool TrafficKnown,Occupied,Available,Assigned,FirstInQueue; }

    public struct AirbaseInfo
    {
        public string InternalName;
        public int InstanceId;
        public string Name;
        public GPos Position;
        public float RadiusM;
        public bool IsCarrier;           // attached/mobile airbase or carrier-style runway equipment
        public float RunwayHeadingDeg;   // NaN when no runway data
        public string RunwayName;        // e.g. "09", may be null
        public LandingPadInfo[] LandingPads;
        public RunwayInfo[] Runways;      // native operating directions, not invented reciprocals
    }

    public struct BaseControlInfo {
        public int Id; public string Name; public bool Friendly, Disabled, IsCarrier;
    }

    public struct StrategicDefenseInfo {
        public int Id;public string Name;public GPos Position;public float CaptureRadiusM,ControlBalance;
        public bool ControlKnown,Friendly,Disabled,Capturable;
    }

    public struct ObjectiveInfo
    {
        public string Name;
        public bool HasPosition;         // some objectives (e.g. "successful sortie") have no position
        public GPos Position;            // closest position of this objective to the player
        public float DistanceM;          // sort key; float.MaxValue when HasPosition is false
    }

    public struct RadarEmitterInfo
    {
        public uint Id;
        public string DisplayName;
        public GPos Position;
    }

    public struct MissileThreat
    {
        public uint Id;
        public GPos Position;
        public float BearingFromPlayerDeg;
        public float DistanceM;
    }

    public struct UnitLifecycleInfo
    {
        public bool HasMovementGoal;
        public GPos MovementGoal;
        public bool HasHeading;
        public float HeadingDeg;
        public string NativeName, ModelName;
        public string TypeCode,DefinitionKey;
        public float LengthM,AntiAir,AntiSurface;
        public bool IsHelicopter,IsCargoAircraft,HasRadarPayload;
        public UnityEngine.Vector3 Velocity;
        public bool IsShip, IsBuilding;
        public uint Id;
        public string DisplayName;
        public GPos Position;
        public bool Disabled;
        public bool IsAircraft;
        public bool IsGroundVehicle;
        public bool IsMissile;
        public bool IsFriendly;
        public bool IsPlayer;
        public bool Grounded;
        public bool PilotEjected;
        public bool CameoAirborne, CameoFallingOnFire;
    }

    /// <summary>Per-tick view of game state. One instance is reused (main thread only);
    /// lists retain capacity to keep steady-state allocations at zero.</summary>
    public sealed class Snapshot
    {
        public float Time;               // mission time seconds
        public GameMode Mode;
        public int MissionInstanceId,LocalFactionInstanceId;
        public bool InMission;
        public bool HasUnitSnapshot;
        public UnitsSystem Units;
        public PlayerState Player;
        public readonly List<ContactInfo> Contacts = new List<ContactInfo>(64);        // detected enemy contacts
        public readonly List<AirbaseInfo> FriendlyAirbases = new List<AirbaseInfo>(8);
        public readonly List<AirbaseInfo> RadioLocations=new List<AirbaseInfo>(32);
        public readonly List<RadioRelayInfo> RadioRelays=new List<RadioRelayInfo>(32);
        public readonly List<MissileThreat> MissileThreats = new List<MissileThreat>(8);
        public readonly List<UnitLifecycleInfo> UnitLifecycles = new List<UnitLifecycleInfo>(256);
        public bool HasSelectedTarget;
        public ContactInfo SelectedTarget;
        public readonly List<StrategicDefenseInfo> StrategicDefenses=new List<StrategicDefenseInfo>(16);
        public readonly List<BaseControlInfo> BaseControls=new List<BaseControlInfo>(32);
        public int BaseControlFactionId;
        public readonly List<ObjectiveInfo> Objectives = new List<ObjectiveInfo>(8);   // active, non-hidden
        public readonly List<RadarEmitterInfo> RadarEmitters = new List<RadarEmitterInfo>(16); // hostile active surface emitters

        public void Clear()
        {
            MissionInstanceId=LocalFactionInstanceId=0;
            InMission = false;
            HasUnitSnapshot=false;
            Player = default;
            Contacts.Clear();
            FriendlyAirbases.Clear();
            RadioLocations.Clear();
            RadioRelays.Clear();
            MissileThreats.Clear();
            UnitLifecycles.Clear();
            HasSelectedTarget = false;
            SelectedTarget = default;
            StrategicDefenses.Clear();
            BaseControls.Clear(); BaseControlFactionId=0;
            Objectives.Clear();
            RadarEmitters.Clear();
        }
    }
}
