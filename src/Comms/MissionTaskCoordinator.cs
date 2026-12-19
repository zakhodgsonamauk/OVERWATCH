using System;
using System.Collections.Generic;
using System.Linq;
using Overwatch.Game;
using Overwatch.Speech;
namespace Overwatch.Comms
{
    internal sealed class MissionTaskCoordinator
    {
        internal bool Active;
        internal uint TargetId;
        internal uint KeyId;
        internal readonly List<uint> TargetIds=new List<uint>();
        readonly HashSet<uint> _destroyed=new HashSet<uint>();
        internal GPos Position;
        internal string Label;
        internal FlightMissionRole Role;
        private float _seenAt;
        internal string FailureReason;
        internal bool Destroyed(uint id)
        {
            if(!Active||id==0||!TargetIds.Contains(id))return false;
            _destroyed.Add(id);foreach(uint member in TargetIds)if(!_destroyed.Contains(member)){if(_destroyed.Contains(TargetId))TargetId=member;return false;}
            Clear();return true;
        }
        internal HotState.Coord Capture()
        {
            var c=new HotState.Coord{Active=Active,TargetId=TargetId,KeyId=KeyId,X=Position.x,Y=Position.y,Z=Position.z,Label=Label,Role=(int)Role,SeenAt=_seenAt};
            c.TargetIds.AddRange(TargetIds);return c;
        }
        /// <summary>Hot reload: puts a saved assignment back without speaking or raising events. Destroyed ids are not kept; the next Update re-derives them.</summary>
        internal void Restore(HotState.Coord c)
        {
            Clear();if(c==null)return;
            Active=c.Active;TargetId=c.TargetId;KeyId=c.KeyId;TargetIds.AddRange(c.TargetIds);
            Position=new GPos(c.X,c.Y,c.Z);Label=c.Label;Role=(FlightMissionRole)c.Role;_seenAt=c.SeenAt;
        }
        internal void Clear(){Active=false;TargetId=KeyId=0;Label=null;TargetIds.Clear();_destroyed.Clear();}
        private static UnitLifecycleInfo Unit(Snapshot s,uint id)
        {foreach(var u in s.UnitLifecycles)if(u.Id==id)return u;return default(UnitLifecycleInfo);}
        internal bool TryAssign(Snapshot s,FlightMissionRole role,string pilot,string station,out string reply,uint exactTarget=0,IEnumerable<uint> exactTargets=null,Func<GPos,bool> area=null)
        {
            var candidate = new MissionTaskCoordinator();
            if (!candidate.TrySelect(s, role, pilot, station, out reply, exactTarget, exactTargets, area))
            { FailureReason = candidate.FailureReason; return false; }
            if (exactTargets != null && !new HashSet<uint>(candidate.TargetIds).SetEquals(exactTargets))
            { FailureReason = "One or more requested targets are no longer available."; reply = null; return false; }
            Clear();
            Active = candidate.Active; TargetId = candidate.TargetId; KeyId = candidate.KeyId;
            TargetIds.AddRange(candidate.TargetIds); Position = candidate.Position; Label = candidate.Label;
            Role = candidate.Role; _seenAt = candidate._seenAt; FailureReason = null;
            return true;
        }
        private bool TrySelect(Snapshot s,FlightMissionRole role,string pilot,string station,out string reply,uint exactTarget,IEnumerable<uint> exactTargets,Func<GPos,bool> area=null)
        {
            Clear();reply=null;Role=role;FailureReason="No currently observed enemy target matches that role within eighty kilometers.";
            if(role==FlightMissionRole.None)return false;
            float best=float.PositiveInfinity;ContactInfo chosen=default(ContactInfo);string roleName=Name(role);
            foreach(var c in s.Contacts)
            {
                if(exactTarget!=0&&c.Id!=exactTarget)continue;
                if(c.Id==0||!c.Observed||c.IsMissile)continue;
                if(area!=null&&!area(c.Position))continue;
                var u=Unit(s,c.Id);if(u.Id!=c.Id||u.Disabled||u.IsFriendly)continue;
                bool eligible=role==FlightMissionRole.Cap ? c.IsAircraft :
                    role==FlightMissionRole.MaritimeStrike ? u.IsShip :
                    role==FlightMissionRole.Sead ? !c.IsAircraft && c.IsAirDefense :
                    role==FlightMissionRole.Cas ? u.IsGroundVehicle : !c.IsAircraft && (u.IsGroundVehicle||u.IsBuilding||u.IsShip);
                if(!eligible)continue;
                float distance=GPos.Distance2D(s.Player.Position,c.Position);if(distance>80000f&&area==null)continue;
                float score=distance;
                if(role==FlightMissionRole.Cas)
                {
                    float friendly=float.PositiveInfinity;
                    foreach(var f in s.UnitLifecycles)if(f.IsFriendly&&f.IsGroundVehicle&&!f.Disabled)friendly=Math.Min(friendly,GPos.Distance2D(f.Position,c.Position));
                    // Prefer close support, but a known ground target remains useful tasking
                    // even when friendly ground units have not reached its area yet.
                    score=distance*.3f+Math.Min(friendly,20000f);
                }
                if(score<best){best=score;chosen=c;}
            }
            if(float.IsPositiveInfinity(best) && role==FlightMissionRole.Sead)
            {
                foreach(var emitter in s.RadarEmitters)
                {
                    if(exactTarget!=0&&emitter.Id!=exactTarget)continue;
                    var u=Unit(s,emitter.Id);if(emitter.Id==0||u.Id!=emitter.Id||u.Disabled||u.IsFriendly||u.IsMissile||u.IsAircraft)continue;
                    if(area!=null&&!area(emitter.Position))continue;
                    float distance=GPos.Distance2D(s.Player.Position,emitter.Position);
                    if(distance<best&&(distance<=80000f||area!=null)){best=distance;chosen=new ContactInfo{Id=emitter.Id,Position=emitter.Position,DisplayName=emitter.DisplayName,Observed=true};}
                }
            }
            if(float.IsPositiveInfinity(best))return false;
            Active=true;TargetId=KeyId=chosen.Id;TargetIds.Add(chosen.Id);Position=chosen.Position;_seenAt=s.Time;
            if(exactTargets!=null)foreach(uint id in exactTargets)
                if(!TargetIds.Contains(id)&&MapTaskBoardPolicy.KnownMissionTarget(s,role,id))TargetIds.Add(id);
            if(string.IsNullOrWhiteSpace(chosen.DisplayName))chosen.DisplayName=role==FlightMissionRole.Sead?"enemy radar emitter":"enemy target";
            Label=roleName+" — "+(TargetIds.Count>1?TargetIds.Count+"-vehicle convoy/group":chosen.DisplayName);
            string location=RadioLocation.Relative(s,Position);
            reply=pilot+", "+station+". "+roleName+" task: "+chosen.DisplayName+(location.Length>0?", "+location:"")+". Bearing "+NumberSpeech.Bearing(GPos.Bearing(s.Player.Position,Position))+", "+RadioText.FormatRange(GPos.Distance2D(s.Player.Position,Position),s.Units)+". Marked red on your map and HUD.";
            return true;
        }
        internal string Update(Snapshot s)
        {
            if(!Active)return null;
            foreach(var u in s.UnitLifecycles)if(u.Disabled&&TargetIds.Contains(u.Id))_destroyed.Add(u.Id);
            uint anchor=0;foreach(uint id in TargetIds)if(!_destroyed.Contains(id)){anchor=id;break;}
            if(anchor==0){Clear();return "All assigned targets destroyed. Task complete.";}
            if(_destroyed.Contains(TargetId))TargetId=anchor;
            int seen=0;GPos center=default(GPos);
            foreach(var c in s.Contacts)if(TargetIds.Contains(c.Id)&&!_destroyed.Contains(c.Id)&&c.Observed){center.x+=c.Position.x;center.y+=c.Position.y;center.z+=c.Position.z;seen++;}
            if(seen>0){Position=new GPos(center.x/seen,center.y/seen,center.z/seen);_seenAt=s.Time;}
            if(seen==0&&Role==FlightMissionRole.Sead)foreach(var e in s.RadarEmitters)if(e.Id==TargetId){Position=e.Position;_seenAt=s.Time;break;}
            if(s.Time-_seenAt>60f){Clear();return "Assigned target track is stale. Red task marker cleared. Request fresh tasking.";}
            return null;
        }
        internal string Vector(Snapshot s,string pilot,string station)
        {
            string location=RadioLocation.Relative(s,Position);
            return pilot+", "+station+". "+Label+". Last observed bearing "+NumberSpeech.Bearing(GPos.Bearing(s.Player.Position,Position))+", "+RadioText.FormatRange(GPos.Distance2D(s.Player.Position,Position),s.Units)+"."+(location.Length>0?" Target is "+location+".":"");
        }
        internal static string Name(FlightMissionRole role)
        {switch(role){case FlightMissionRole.Cas:return "CAS";case FlightMissionRole.Cap:return "CAP intercept";case FlightMissionRole.Sead:return "SEAD";case FlightMissionRole.MaritimeStrike:return "Maritime strike";case FlightMissionRole.SearchAndDestroy:return "Search and destroy";default:return "Strike";}}
    }
}
