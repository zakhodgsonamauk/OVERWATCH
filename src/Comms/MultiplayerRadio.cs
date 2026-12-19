using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BepInEx.Logging;
using HarmonyLib;
using Mirage;
using Mirage.Serialization;
using Overwatch.Game;
using Overwatch.Audio;
using UnityEngine;
using NativePlayer=NuclearOption.Networking.Player;
using NativeManager=NuclearOption.Networking.NetworkManagerNuclearOption;
namespace Overwatch.Comms {
 [NetworkMessage] internal struct OverwatchRadioWire112 {public byte[] Data;}
 internal sealed class MpOffer {internal uint Id,Owner;internal string Name,Threat;internal bool Naval;internal byte State;internal float Damage,AttackAge;internal readonly List<uint> Attackers=new List<uint>();}
 internal static partial class MultiplayerRadio {
  internal const string Hello="OVERWATCH radio: sync capability check (149).",Ready="OVERWATCH-RADIO-149-READY";
  static Config _cfg;static ManualLogSource _log;static RadioAudioPlayer _output;static CommsDirector _director;static GameObject _object;static NativeManager _manager;
  private const int DiscoveryAttemptLimit = 2;
  private static int _syncHelloAttempts;
  static string _packSignature;static NativePlayer _hostPlayer;static MessageHandler _serverHandler,_clientHandler;static bool _discovering,_trustedHost,_host,_hadSession;static float _nextHello,_lastWelcome,_nextState,_nextLease,_nextWarning;static int _mission,_faction;static uint _serial,_rosterRevision,_request,_pendingTarget;static ulong _epoch;static string _pendingText;static float _pendingAt;static bool _replay,_commandApproved;static int _pendingAircraft,_pendingMission,_pendingFaction;
  static readonly Dictionary<INetworkPlayer,uint> Peers=new Dictionary<INetworkPlayer,uint>();static readonly Dictionary<INetworkPlayer,float> PeerRates=new Dictionary<INetworkPlayer,float>();
  static readonly Dictionary<uint,MpOffer> Offers=new Dictionary<uint,MpOffer>();static readonly MpTaskLedger Ledger=new MpTaskLedger();static readonly MpRosterAssembler Assembler=new MpRosterAssembler();static readonly Dictionary<MpKind,uint> Seen=new Dictionary<MpKind,uint>();
  internal static readonly MpVoicePlayback Voice=new MpVoicePlayback();
  internal static bool Active=>_cfg!=null&&_cfg.MultiplayerSync.Value&&_epoch!=0&&(_host||_trustedHost);
  internal static bool ClientSynchronized=>Active&&!_host;
  internal static bool Replaying=>_replay;
  internal static uint LocalId {get{NativePlayer p;return GameManager.GetLocalPlayer<NativePlayer>(out p)&&p!=null?p.PlayerRef.PlayerId:0;}}
  internal static bool Host=>Active&&_host;
  internal static void AddSpeechTargets(List<string> targets,List<string> ships)
  {
   if(!Active)return;
   uint local=LocalId;
   foreach(var offer in Offers.Values)
   {
    if(offer.State!=0||string.IsNullOrEmpty(offer.Name))continue;
    if(offer.Naval)ships.Add(offer.Name);
    if(offer.Owner!=0&&offer.Owner!=local)
     targets.RemoveAll(name=>string.Equals(name,offer.Name,StringComparison.OrdinalIgnoreCase));
    else if(offer.Threat!="naval-resupply")targets.Add(offer.Name);
   }
  }
  internal static bool ShowStatus=>_hadSession;
  internal static string Status=>Active&&!PlayerRadioIdentity.Delivered?"CONTACT TOWER / CLEARANCE DELIVERY":(PlayerRadioIdentity.Assigned==null?"":PlayerRadioIdentity.Assigned+" | ")+StatusCore;
  static string StatusCore=>Active?(_host?"HOST SYNC / "+Peers.Count+" PEERS":"HOST SYNC"):PlayerVoiceEnabled?"TEAM RADIO / VOICE ONLY":_hadSession?(_discovering?"RADIO CONNECTING":"RADIO NOT SYNCHRONIZED"):"LOCAL RADIO";
  internal static void Initialize(Config cfg,RadioAudioPlayer output,CommsDirector director,GameObject obj,ManualLogSource log){_cfg=cfg;_output=output;_director=director;_object=obj;_log=log;_packSignature=PackSignature(ContentPaths.Root);Writer<OverwatchRadioWire112>.Write=WriteWire;Reader<OverwatchRadioWire112>.Read=ReadWire;MessagePacker.RegisterMessage<OverwatchRadioWire112>();}
  static void WriteWire(NetworkWriter w,OverwatchRadioWire112 m){var b=m.Data??new byte[0];if(b.Length>MpPacket.MaxBytes)throw new InvalidDataException();w.WriteUInt16((ushort)b.Length);foreach(byte x in b)w.WriteByte(x);}
  static OverwatchRadioWire112 ReadWire(NetworkReader r){if(!r.CanReadBytes(2))return default(OverwatchRadioWire112);int n=r.ReadUInt16();if(n>MpPacket.MaxBytes||!r.CanReadBytes(n))return default(OverwatchRadioWire112);var b=new byte[n];for(int i=0;i<n;i++)b[i]=r.ReadByte();return new OverwatchRadioWire112{Data=b};}
  static NativePlayer Player(INetworkPlayer peer)=>(peer as NetworkPlayer)?.Identity?.GetComponent<NativePlayer>();
  static bool SameFaction(NativePlayer p){NativePlayer local;return p!=null&&p.HQ!=null&&GameManager.GetLocalPlayer<NativePlayer>(out local)&&local!=null&&p.HQ==local.HQ&&(_faction==0||local.HQ.GetInstanceID()==_faction);}
  internal static string PackSignature(string root){using(var hash=SHA256.Create())using(var data=new MemoryStream()){foreach(string name in new[]{"Overwatch.dll","RecordedRadio/catalog.jsonl","CasComponents/catalog.jsonl","cast-assignments.jsonl"}){string path=name=="Overwatch.dll"?Path.Combine(ContentPaths.PluginRoot,"Overwatch.dll"):Path.Combine(root,name);if(!File.Exists(path))return "missing";using(var file=File.OpenRead(path)){var digest=hash.ComputeHash(file);data.Write(digest,0,digest.Length);}}string addresses=Path.Combine(root,"RecordedRadio/player-addresses.jsonl");if(File.Exists(addresses))using(var file=File.OpenRead(addresses)){var digest=hash.ComputeHash(file);data.Write(digest,0,digest.Length);}var loaded=BitConverter.GetBytes(Overwatch.Speech.RecordedRadioLibrary.Current.LoadedLines);data.Write(loaded,0,loaded.Length);var headers=BitConverter.GetBytes(Overwatch.Speech.RecordedRadioLibrary.Current.AddressHeaderCount);data.Write(headers,0,headers.Length);return BitConverter.ToString(hash.ComputeHash(data.ToArray())).Replace("-","").ToLowerInvariant();}}
  internal static bool DiscoveryRequest(INetworkPlayer peer,string bank){if(_cfg==null||!_cfg.MultiplayerSync.Value||_manager==null||!_manager.Server.Active||peer==null||!peer.IsAuthenticated||!SameFaction(Player(peer)))return false;var p=Player(peer);var chat=UnityEngine.Object.FindObjectOfType<NuclearOption.Chat.ChatManager>();NativePlayer local;if(chat==null||!GameManager.GetLocalPlayer<NativePlayer>(out local)||local==null)return false;if(bank!=_packSignature||bank.Length!=64){chat.TargetReceiveMessage(peer,"OVERWATCH: audio pack mismatch. Install the same Full build and complete recordings as the host before synchronizing.",local,true);return true;}int identity=AssignPeerIdentity(p);if(identity==0)return false;Peers[peer]=p.PlayerRef.PlayerId;chat.TargetReceiveMessage(peer,Ready,local,true);Send(peer,MpKind.Welcome,w=>{w.Write(LocalId);w.Write((byte)identity);w.Write(DeliveredSlots.Contains(identity));});SendState(peer);_log?.LogInfo("OVERWATCH peer connected: "+p.PlayerRef.PlayerId);return true;}
  internal static bool DiscoveryResponse(NativePlayer sender){if(!_discovering||sender==null||!sender.IsHostPlayer||!SameFaction(sender))return false;_hostPlayer=sender;_trustedHost=true;_lastWelcome=Time.unscaledTime;return true;}
  internal static void BeforePoll(Snapshot s){
   if(_cfg==null)return;
   var manager=NativeManager.i;bool network=s!=null&&s.InMission&&(s.Mode==GameMode.MultiplayerHost||s.Mode==GameMode.MultiplayerClient);
   if(!network||!_cfg.MultiplayerSync.Value||manager==null){if(_hadSession)Reset();return;}
   bool host=manager.Server!=null&&manager.Server.Active&&manager.Server.IsHost;
   if(manager!=_manager||s.MissionInstanceId!=_mission||s.LocalFactionInstanceId!=_faction||host!=_host){Reset();_manager=manager;_host=host;_mission=s.MissionInstanceId;_faction=s.LocalFactionInstanceId;_hadSession=true;if(host)_epoch=NewEpoch();BeginPlayerIdentity(host);}
   ReserveJoinOrder();Register();TickTeamVoiceDiscovery(s);
   if(!_host&&_trustedHost&&Time.unscaledTime-_lastWelcome>12){ResetRadioTimeline();_trustedHost=false;_epoch=0;_discovering=false;PlayerRadioIdentity.AwaitHost();_nextHello=Time.unscaledTime+3;FriendlyTacticalRegistry.Current.ClearShared();_log?.LogWarning("OVERWATCH host synchronization lost; holding synchronized radio until discovery reconnects.");}
   if(!_host&&(_voiceHost==null||SameFaction(_voiceHost))&&s.Player.Valid&&!_discovering&&_syncHelloAttempts<DiscoveryAttemptLimit&&Time.unscaledTime>=_nextHello)
   {
    var chat=UnityEngine.Object.FindObjectOfType<NuclearOption.Chat.ChatManager>();
    if(chat!=null){
     _discovering=true;
     _syncHelloAttempts++;
     _nextHello=Time.unscaledTime+15;
     NuclearOption.Chat.ChatManager.SendChatMessage(Hello+" "+_packSignature,true);
    }
   }
   if(!_host&&_discovering&&!_trustedHost&&Time.unscaledTime>_nextHello){_log?.LogInfo(_syncHelloAttempts<DiscoveryAttemptLimit ? "OVERWATCH host synchronization unavailable; retrying once." : "OVERWATCH host synchronization unavailable. Check the host build and radio settings.");_discovering=false;_nextHello=Time.unscaledTime+15;}
   if(_pendingText!=null&&Time.unscaledTime-_pendingAt>5){_pendingText=null;_output?.ShowSubtitle(RadioRole.System,"Support assignment timed out. Previous task retained.",4);}
  }
  static ulong NewEpoch(){var b=Guid.NewGuid().ToByteArray();return BitConverter.ToUInt64(b,0)|1UL;}
  static void Register(){if(_manager==null)return;if(_manager.Server!=null&&_manager.Server.Active&&_manager.Server.MessageHandler!=null&&_serverHandler!=_manager.Server.MessageHandler){_serverHandler=_manager.Server.MessageHandler;_serverHandler.RegisterHandler<OverwatchRadioWire112>(OnServer,true);}if(_manager.Client!=null&&_manager.Client.MessageHandler!=null&&_clientHandler!=_manager.Client.MessageHandler){_clientHandler=_manager.Client.MessageHandler;_clientHandler.RegisterHandler<OverwatchRadioWire112>(OnClient,true);}}
  internal static void AfterPoll(Snapshot s){if(!Active)return;float now=Time.unscaledTime;Ledger.Expire(now);foreach(var id in SharedReceipts.Where(x=>now>x.Value.Until).Select(x=>x.Key).ToArray())SharedReceipts.Remove(id);if(_host){foreach(var peer in Peers.Keys.ToArray())if(!peer.IsConnected||!SameFaction(Player(peer))){_log?.LogInfo("MP radio peer left faction/session: "+Peers[peer]+"; releasing task claims.");Ledger.Release(Peers[peer]);MissionLedger.Release(Peers[peer]);Peers.Remove(peer);PeerRates.Remove(peer);}if(now>=_nextState){_nextState=now+2;RefreshOffers(s);foreach(var peer in Peers.Keys.ToArray())SendState(peer);}}if(now>=_nextLease){_nextLease=now+5;uint target=s.Player.Valid&&!s.Player.Destroyed&&!s.Player.Ejected?_director.SharedActiveTarget:0;Ledger.Lease(LocalId,target,now);if(!_host)SendHost(MpKind.Lease,w=>w.Write(target));}TickTowerTraffic();TickMissions();}
  static void Send(INetworkPlayer peer,MpKind kind,Action<BinaryWriter> body){if(peer==null||!peer.IsConnected||!SameFaction(Player(peer)))return;var packet=new MpPacket{Kind=kind,Epoch=_epoch,Serial=++_serial,Body=MpPacket.Data(body)};var concrete=peer as NetworkPlayer;if(concrete!=null)concrete.Send(new OverwatchRadioWire112{Data=packet.Encode()},kind==MpKind.Voice?Channel.Unreliable:Channel.Reliable);}
  static void SendHost(MpKind kind,Action<BinaryWriter> body){if(!ClientSynchronized||_manager?.Client==null||!_manager.Client.IsConnected)return;var packet=new MpPacket{Kind=kind,Epoch=_epoch,Serial=++_serial,Body=MpPacket.Data(body)};_manager.Client.Send(new OverwatchRadioWire112{Data=packet.Encode()},kind==MpKind.Voice?Channel.Unreliable:Channel.Reliable);}
  static void OwnershipChanged(){foreach(var e in Offers.Values){uint owner=Ledger.Claims.TryGetValue(e.Id,out var claim)?claim.Owner:0;if(owner==e.Owner)continue;e.Owner=owner;foreach(var peer in Peers.Keys.ToArray())Send(peer,MpKind.TaskOwner,w=>{w.Write(e.Id);w.Write(owner);});}}
  internal static bool Assigned(uint id)=>Active&&(_host?Ledger.OtherOwns(id,0,Time.unscaledTime):Offers.TryGetValue(id,out var offer)&&offer.Owner!=0);
  static void Warn(Exception e){if(Time.unscaledTime>=_nextWarning){_nextWarning=Time.unscaledTime+10;_log?.LogWarning("OVERWATCH ignored invalid radio packet: "+e.GetType().Name);}}
  static void OnServer(INetworkPlayer peer,OverwatchRadioWire112 data){if(!_host||!MpPacket.TryRead(data.Data,out var p))return;try{if(IsVoiceFrame(p.Kind)){ReadTeamVoiceServer(peer,p);return;}if(!Peers.TryGetValue(peer,out uint owner)||!SameFaction(Player(peer))||p.Epoch!=_epoch)return;float now=Time.unscaledTime;using(var r=p.Reader())switch(p.Kind){
   case MpKind.MissionClaim:case MpKind.MissionCommit:case MpKind.MissionLease:ReadMissionServer(peer,owner,p.Kind,r);break;
   case MpKind.TowerTrafficRequest:ReadTowerTrafficRequest(peer,owner,r);break;
   case MpKind.TimelineRequest:TimelineRequest(peer,owner,r);break;
   case MpKind.TimelineReady:{uint id=r.ReadUInt32();bool ready=r.ReadBoolean();if(r.BaseStream.Position!=r.BaseStream.Length)break;if(Timeline.TryGetValue(id,out var call)){call.Ready.Add(peer);if(!ready)_log?.LogWarning("MP peer could not prepare shared radio audio: player="+owner+" id="+id);}break;}
   case MpKind.TimelineHeard:{uint id=r.ReadUInt32();if(r.BaseStream.Position==r.BaseStream.Length&&(Timeline.TryGetValue(id,out var call)||FinishedTimeline.TryGetValue(id,out call))&&call.Start>0&&SharedRadioNow>=call.End-.25&&SharedRadioNow<=call.End+5&&SharedRadioSchedulePolicy.CanAcknowledge(call,owner))FinishTimelineOrigin(call);break;}
   case MpKind.TimelineEnd:{uint id=r.ReadUInt32();byte reason=r.ReadByte();if(reason==0&&r.BaseStream.Position==r.BaseStream.Length&&Timeline.TryGetValue(id,out var call)&&call.Reply.Origin==owner&&CanCancelScheduled(call,false))EndTimeline(call,0);break;}
   case MpKind.ClockPing:{double sent=r.ReadDouble();if(r.BaseStream.Position==r.BaseStream.Length&&!double.IsNaN(sent)&&!double.IsInfinity(sent)&&sent>=0){double host=Time.unscaledTime;Send(peer,MpKind.ClockPong,w=>{w.Write(sent);w.Write(host);});}break;}
   case MpKind.Claim:{if(PeerRates.TryGetValue(peer,out float at)&&now-at<.25f)return;PeerRates[peer]=now;uint request=r.ReadUInt32(),target=r.ReadUInt32();bool ok=Offers.TryGetValue(target,out var offer)&&offer.State==0&&Ledger.Reserve(target,owner,request,now);_log?.LogInfo("MP task reservation: player="+owner+" target="+target+" request="+request+" granted="+ok);OwnershipChanged();Send(peer,MpKind.Grant,w=>{w.Write(request);w.Write(target);w.Write(ok);});break;}
   case MpKind.Commit:{uint request=r.ReadUInt32(),target=r.ReadUInt32();bool accepted=r.ReadBoolean();bool committed=Ledger.Commit(target,owner,request,accepted,now);_log?.LogInfo("MP task commit: player="+owner+" target="+target+" accepted="+accepted+" committed="+committed);OwnershipChanged();break;}
   case MpKind.Lease:Ledger.Lease(owner,r.ReadUInt32(),now);OwnershipChanged();break;
   case MpKind.ClearanceDelivery:if(r.BaseStream.Position==r.BaseStream.Length&&(!PeerRates.TryGetValue(peer,out float deliveryAt)||now-deliveryAt>=.5f)){PeerRates[peer]=now;GrantClearanceDelivery(peer);}break;
   case MpKind.Heard:Heard(peer,r.ReadUInt32());break;
   case MpKind.StationReply:RelayStationReply(peer,owner,MpStationReply.Read(r,false));break;
  }}catch(Exception e){Warn(e);}}
  static void OnClient(INetworkPlayer peer,OverwatchRadioWire112 data){if(_host||!MpPacket.TryRead(data.Data,out var p))return;try{if(IsTeamVoicePacket(p.Kind)){ReadTeamVoiceClient(p);return;}if(!_trustedHost||!SameFaction(_hostPlayer))return;_lastWelcome=Time.unscaledTime;using(var r=p.Reader()){
   if(p.Kind==MpKind.Welcome){if(!_discovering)return;uint host=r.ReadUInt32();int slot=r.ReadByte();bool delivered=r.ReadBoolean();if(host==0||p.Epoch==0||_hostPlayer==null||host!=_hostPlayer.PlayerRef.PlayerId||!PlayerRadioIdentity.Assign(slot))return;if(delivered)PlayerRadioIdentity.Deliver();_epoch=p.Epoch;_syncHelloAttempts=0;Seen.Clear();Assembler.Reset();_lastWelcome=Time.unscaledTime;_log?.LogInfo("OVERWATCH synchronized with host; shared radio session "+_epoch);return;}
   if(p.Epoch!=_epoch||_epoch==0)return;
   if(p.Kind!=MpKind.Roster&&p.Kind!=MpKind.Offers){if(Seen.TryGetValue(p.Kind,out uint seen)&&p.Serial<=seen)return;Seen[p.Kind]=p.Serial;}
   switch(p.Kind){
    case MpKind.MissionGrant:case MpKind.MissionState:ReadMissionClient(p.Kind,r);break;
    case MpKind.TowerTrafficAdvice:ReadTowerTrafficAdvice(r);break;
    case MpKind.TimelineOffer:ReadTimelinePacket(r);break;
    case MpKind.TimelineStart:ReadTimelineStart(r);break;
    case MpKind.TimelineEnd:ReadTimelineEnd(r);break;
    case MpKind.GeneratedAudio:ReadGeneratedAudio(r);break;
    case MpKind.ClockPong:{double sent=r.ReadDouble(),host=r.ReadDouble();if(r.BaseStream.Position==r.BaseStream.Length)TimelineClock.Observe(sent,Time.unscaledTime,host);break;}
    case MpKind.Roster:ReadRoster(p,r);break;
    case MpKind.TaskOwner:{uint target=r.ReadUInt32(),owner=r.ReadUInt32();if(Offers.TryGetValue(target,out var offer))offer.Owner=owner;break;}
    case MpKind.Offers:ReadOffers(r);break;
    case MpKind.Broadcast:ReadBroadcast(r);break;
    case MpKind.StationReply:ReadStationReply(r);break;
    case MpKind.PlayerIdentity:ReadPlayerIdentities(r);break;
    case MpKind.ClearanceDelivery:{int slot=r.ReadByte();if(r.BaseStream.Position==r.BaseStream.Length&&slot==PlayerCallsignRoster.SlotFor(PlayerRadioIdentity.Assigned))CompleteClearanceDelivery();break;}
    case MpKind.Grant:{uint req=r.ReadUInt32(),target=r.ReadUInt32();bool ok=r.ReadBoolean();if(req!=_request||target!=_pendingTarget||_pendingText==null)return;string text=_pendingText;_pendingText=null;_log?.LogInfo("MP task grant: player="+LocalId+" target="+target+" request="+req+" granted="+ok+" roundtrip_ms="+(int)((Time.unscaledTime-_pendingAt)*1000));bool accepted=false;var world=RadioRuntime.RecognitionSnapshot;Aircraft aircraft;bool scoped=world!=null&&world.Player.Valid&&!world.Player.Destroyed&&!world.Player.Ejected&&world.Player.AircraftInstanceId==_pendingAircraft&&world.MissionInstanceId==_pendingMission&&world.LocalFactionInstanceId==_pendingFaction&&GameManager.GetLocalAircraft(out aircraft)&&aircraft!=null&&aircraft.GetInstanceID()==_pendingAircraft&&!aircraft.disabled&&!aircraft.HasEjected();if(ok&&scoped){_commandApproved=true;try{accepted=_director.RunSharedCommand(text,target);}finally{_commandApproved=false;}}else _output.ShowSubtitle(RadioRole.System,"Another aircraft already has that support task. Previous task retained.",5);SendHost(MpKind.Commit,w=>{w.Write(req);w.Write(target);w.Write(accepted);});break;}
   }
  }}catch(Exception e){Warn(e);}}
  static void RefreshOffers(Snapshot s){Offers.Clear();foreach(var offer in _director.ExportSharedOffers()){if(Offers.Count>=160)break;offer.Owner=Ledger.Claims.TryGetValue(offer.Id,out var claim)?claim.Owner:0;Offers[offer.Id]=offer;}}
  static void SendState(INetworkPlayer peer){if(_epoch==0)return;SendTimelineState(peer);SendPlayerIdentities(peer);var rows=_director.ExportSharedRoster();uint rev=++_rosterRevision;int pages=Math.Max(1,(rows.Count+63)/64);for(int page=0;page<pages;page++){int index=page;Send(peer,MpKind.Roster,w=>{w.Write(rev);w.Write((byte)index);w.Write((byte)pages);int n=Math.Min(64,rows.Count-index*64);w.Write((byte)n);for(int i=0;i<n;i++){var e=rows[index*64+i];w.Write(e.Id);w.Write(e.Leader);w.Write(e.Kind);MpPacket.Text(w,e.Name,64);}});}var offers=Offers.Values.Take(160).ToArray();int offerPages=Math.Max(1,(offers.Length+31)/32);for(int page=0;page<offerPages;page++){int index=page;Send(peer,MpKind.Offers,w=>{w.Write(rev);w.Write((byte)index);w.Write((byte)offerPages);int count=Math.Min(32,offers.Length-index*32);w.Write((byte)count);for(int i=0;i<count;i++){var e=offers[index*32+i];w.Write(e.Id);w.Write(e.Owner);w.Write(e.Naval);w.Write(e.State);w.Write(e.Damage);w.Write(e.AttackAge);MpPacket.Text(w,e.Name,64);MpPacket.Text(w,e.Threat,96);w.Write((byte)Math.Min(8,e.Attackers.Count));foreach(uint id in e.Attackers.Take(8))w.Write(id);}});}}

  static void ReadRoster(MpPacket p,BinaryReader r){uint rev=r.ReadUInt32();int page=r.ReadByte(),pages=r.ReadByte(),n=r.ReadByte();if(n>64)return;var entries=new List<MpRosterEntry>();for(int i=0;i<n;i++)entries.Add(new MpRosterEntry{Id=r.ReadUInt32(),Leader=r.ReadUInt32(),Kind=r.ReadByte(),Name=MpPacket.Text(r,64)});var done=Assembler.Add(rev,page,pages,entries,Time.unscaledTime);if(done!=null)FriendlyTacticalRegistry.Current.ApplyRoster(done);}
  static uint _offerRevision,_offerComplete;static readonly Dictionary<int,List<MpOffer>> OfferParts=new Dictionary<int,List<MpOffer>>();static int _offerPages;
  static void ReadOffers(BinaryReader r){uint rev=r.ReadUInt32();int page=r.ReadByte(),pages=r.ReadByte(),n=r.ReadByte();if(rev<=_offerComplete||pages<1||pages>5||page>=pages||n>32)return;if(rev!=_offerRevision){if(rev<_offerRevision)return;OfferParts.Clear();_offerRevision=rev;_offerPages=pages;}if(pages!=_offerPages)return;var offers=new List<MpOffer>();for(int i=0;i<n;i++){var e=new MpOffer{Id=r.ReadUInt32(),Owner=r.ReadUInt32(),Naval=r.ReadBoolean(),State=r.ReadByte(),Damage=r.ReadSingle(),AttackAge=r.ReadSingle(),Name=MpPacket.Text(r,64),Threat=MpPacket.Text(r,96)};int count=r.ReadByte();if(count>8)return;for(int j=0;j<count;j++)e.Attackers.Add(r.ReadUInt32());if(e.Id==0||e.State>1||float.IsNaN(e.Damage)||float.IsInfinity(e.Damage)||float.IsNaN(e.AttackAge)||e.AttackAge<0||e.AttackAge>3600)return;offers.Add(e);}OfferParts[page]=offers;if(OfferParts.Count!=pages)return;Offers.Clear();for(int i=0;i<pages;i++)foreach(var e in OfferParts[i])Offers[e.Id]=e;_offerComplete=rev;OfferParts.Clear();_director.ImportSharedOffers(Offers.Values.ToList());}

  internal static bool InterceptCommand(string text,string player){if(!Active||_commandApproved||!VoiceIntentParser.ContainsSpokenCallsign(text,player)||!VoiceIntentParser.IsGroundSupportAcceptance(text)||VoiceIntentParser.IsGroundSupportDecline(text))return false;if(TaskRequestPending){_output.ShowSubtitle(RadioRole.System,"Wait for the current reservation, or cancel it first.",4);return true;}MpOffer chosen=null;foreach(var e in Offers.Values)if(e.State==0&&VoiceIntentParser.ContainsSpokenCallsign(text,e.Name)){if(chosen!=null)return false;chosen=e;}if(chosen==null){foreach(var e in FriendlyTacticalRegistry.Current.ExportRoster())if(e.Kind!=3&&VoiceIntentParser.ContainsSpokenCallsign(text,e.Name)){_output.ShowSubtitle(RadioRole.System,"No current host support request for that crew. Previous task retained.",4);return true;}return false;}uint target=chosen.Id,req=++_request;if(_host){if(!Ledger.Reserve(target,LocalId,req,Time.unscaledTime)){_output.ShowSubtitle(RadioRole.System,"Another aircraft already has that support task.",4);return true;}OwnershipChanged();_commandApproved=true;bool accepted=false;try{accepted=_director.RunSharedCommand(text,target);}finally{_commandApproved=false;}Ledger.Commit(target,LocalId,req,accepted,Time.unscaledTime);OwnershipChanged();return true;}_pendingText=text;var scope=RadioRuntime.RecognitionSnapshot;_pendingAircraft=scope?.Player.AircraftInstanceId??0;_pendingMission=scope?.MissionInstanceId??0;_pendingFaction=scope?.LocalFactionInstanceId??0;_pendingTarget=target;_pendingAt=Time.unscaledTime;SendHost(MpKind.Claim,w=>{w.Write(req);w.Write(target);});return true;}
  internal static bool OwnedByOther(uint id)=>Active&&(_host?Ledger.OtherOwns(id,LocalId,Time.unscaledTime):Offers.TryGetValue(id,out var e)&&e.Owner!=0&&e.Owner!=LocalId);
  internal static bool Public(RadioRole role,RadioEventType type){if(role==RadioRole.Player||RadioRoles.IsPlayerRole(role)||role==RadioRole.System||role==RadioRole.Tower||(RadioNetPolicy.Direct(type)&&type!=RadioEventType.NavalSinking))return false;switch(type){case RadioEventType.MissileThreat:case RadioEventType.NewContact:case RadioEventType.PictureUpdate:case RadioEventType.VectorToTarget:return false;default:return role==RadioRole.Game||role==RadioRole.Awacs;}}
  internal static bool Outbound(RadioRole role,RadioEventType type,string text,float seconds,uint subject,string voice,int priority){
   if(!Active||_replay)return true;
   if(ScheduleOutbound(role,type,text,seconds,subject,voice,priority))return false;
   if(ShareStationReply(role,type,text,voice,seconds,priority))return true;
   if(!Public(role,type))return true;
   var receipt=GroundSpeechPlayback.Capture(subject,text);
   if(OwnedByOther(subject)&&(receipt?.RequestOffer==true||type==RadioEventType.GroundSupportHail||type==RadioEventType.GroundSupportLead||type==RadioEventType.SupportCoordination||type==RadioEventType.NavalRequest))return false;
   if(!_host)return false;
   if(!GroundSpeechPlayback.IsValid(receipt))return false;
   string key=MpBroadcastGate.Key(role,type,subject,text);
   if(!SentBroadcastGate.Begin(key,Time.unscaledTime,MpBroadcastGate.Window(type,text),out var entry)){
    if(receipt!=null)entry.WhenCompleted(()=>GroundSpeechPlayback.Finished(receipt));
    _log?.LogInfo("MP duplicate public announcement suppressed: "+type+" subject="+subject);return false;
   }
   if(receipt!=null){
    if(ReceiptBroadcastEntries.Count>=512){GroundSpeechReceipt oldest=null;float at=float.PositiveInfinity;foreach(var pair in ReceiptBroadcastEntries)if(pair.Value.At<at){oldest=pair.Key;at=pair.Value.At;}if(oldest!=null)ReceiptBroadcastEntries.Remove(oldest);}
    ReceiptBroadcastEntries[receipt]=entry;
   }
   uint broadcast=++_broadcastSerial;
   if(receipt!=null&&Peers.Count>0)SharedReceipts[broadcast]=new SharedReceipt{Receipt=receipt,Until=Time.unscaledTime+60,Peers=new HashSet<INetworkPlayer>(Peers.Keys)};
   foreach(var peer in Peers.Keys.ToArray())Send(peer,MpKind.Broadcast,w=>{w.Write(broadcast);w.Write((int)role);w.Write((int)type);w.Write(subject);w.Write(priority);w.Write(seconds);MpPacket.Text(w,text,2048);MpPacket.Text(w,voice,256);w.Write(receipt?.RequestOffer??false);w.Write((byte)((receipt?.FinishOnCancel==true?1:0)|(receipt?.SilentOnDestroyed==true?2:0)));MpStationReply.WriteComponents(w,Overwatch.Speech.CasComponentLibrary.Current.ExportPlan(text));});return true;
  }
  static void ReadBroadcast(BinaryReader r){
   uint broadcast=r.ReadUInt32();var role=(RadioRole)r.ReadInt32();var type=(RadioEventType)r.ReadInt32();uint subject=r.ReadUInt32();int priority=r.ReadInt32();float seconds=r.ReadSingle();string text=MpPacket.Text(r,2048),voice=MpPacket.Text(r,256);bool requestOffer=r.ReadBoolean();byte flags=r.ReadByte();var components=MpStationReply.ReadComponents(r);
   if(broadcast==0||flags>3||!Enum.IsDefined(typeof(RadioRole),role)||!Enum.IsDefined(typeof(RadioEventType),type)||!Public(role,type)||float.IsNaN(seconds)||seconds<0||seconds>90||priority<0||priority>1000||r.BaseStream.Position!=r.BaseStream.Length)return;
   if(!RadioNetPanel.CanReceive(role,type,priority))return;
   if(!Overwatch.Speech.CasComponentLibrary.Current.ImportPlan(text,components))return;
   string key=MpBroadcastGate.Key(role,type,subject,text);var epoch=_epoch;
   bool first=ReceivedBroadcastGate.Begin(key,Time.unscaledTime,MpBroadcastGate.Window(type,text),out var entry);
   entry.WhenCompleted(()=>{if(_epoch==epoch)SendHost(MpKind.Heard,w=>w.Write(broadcast));});
   if(!first){_log?.LogInfo("MP duplicate received announcement suppressed: "+type+" subject="+subject);return;}
   var original=GroundSpeechPlayback.Capture(subject,text);
   GroundSpeechPlayback.Plan(subject,text,ReplayReceipt(type,subject,flags,requestOffer,original,entry.Complete));
   _replay=true;try{_output.TransmitPriority(role,type,text,seconds,subject,string.IsNullOrEmpty(voice)?null:voice,priority);}finally{_replay=false;}
  }
  internal static GroundSpeechReceipt ReplayReceipt(RadioEventType type,uint subject,byte flags,bool requestOffer,GroundSpeechReceipt original,Action heard){return new GroundSpeechReceipt{RequestOffer=requestOffer,Memory=original?.Memory,Epoch=original?.Epoch??0,Hail=original?.Hail??false,FinishOnCancel=(flags&1)!=0||type==RadioEventType.NavalSinking,SilentOnDestroyed=(flags&2)!=0||(type>=RadioEventType.NavalContact&&type<=RadioEventType.NavalSinking),ConfirmedDestroyed=original?.ConfirmedDestroyed??(()=>_director?.SharedGroupDestroyed(subject)??false),OnFinished=()=>{if(GroundSpeechPlayback.IsValid(original))original?.OnFinished?.Invoke();heard?.Invoke();}};}
  internal static void TickVoice()
  {
   if(_cfg!=null&&!_cfg.Enabled.Value){Reset();return;}
   if(Active)TickTowerTraffic();
   if(!PlayerVoiceEnabled){Voice.Reset();return;}
   MpVoiceCapture.Tick();
   Voice.Tick(_cfg,_output,_object);
  }
  sealed class SharedReceipt {internal GroundSpeechReceipt Receipt;internal float Until;internal HashSet<INetworkPlayer> Peers;}
  static readonly MpBroadcastGate SentBroadcastGate=new MpBroadcastGate(),ReceivedBroadcastGate=new MpBroadcastGate();
  static readonly Dictionary<GroundSpeechReceipt,MpBroadcastGate.Entry> ReceiptBroadcastEntries=new Dictionary<GroundSpeechReceipt,MpBroadcastGate.Entry>();
  internal static void ReceiptCompleted(GroundSpeechReceipt receipt){if(receipt!=null&&ReceiptBroadcastEntries.TryGetValue(receipt,out var entry)){ReceiptBroadcastEntries.Remove(receipt);entry.Complete();}}
  static uint _broadcastSerial;static readonly Dictionary<uint,SharedReceipt> SharedReceipts=new Dictionary<uint,SharedReceipt>();static readonly HashSet<GroundSpeechReceipt> FinishedReceipts=new HashSet<GroundSpeechReceipt>();
  static void Heard(INetworkPlayer peer,uint id){if(!SharedReceipts.TryGetValue(id,out var item)||!item.Peers.Contains(peer)||Time.unscaledTime>item.Until)return;GroundSpeechPlayback.Finished(item.Receipt);SharedReceipts.Remove(id);}
  internal static bool FinishSharedReceipt(GroundSpeechReceipt receipt){if(!Host)return true;bool shared=SharedReceipts.Values.Any(x=>ReferenceEquals(x.Receipt,receipt))||FinishedReceipts.Contains(receipt);if(!shared)return true;if(FinishedReceipts.Contains(receipt))return false;if(FinishedReceipts.Count>512)FinishedReceipts.Clear();FinishedReceipts.Add(receipt);return true;}
  internal static string SpeakerName(uint owner){string assigned=_playerCallsigns.Name(owner);if(assigned!=null)return assigned;if(_manager!=null)foreach(var p in _manager.GamePlayers)if(p!=null&&p.PlayerRef.PlayerId==owner)return p.ToString();return "Player "+owner;}
  internal static void Reset(){ResetMissions();ResetTowerTraffic();ResetRadioTimeline();ResetPlayerIdentities();ResetStationReplies();ResetTeamVoice();SharedReceipts.Clear();FinishedReceipts.Clear();SentBroadcastGate.Clear();ReceivedBroadcastGate.Clear();ReceiptBroadcastEntries.Clear();OfferParts.Clear();_offerRevision=_offerComplete=0;Ledger.Reset();Offers.Clear();Peers.Clear();PeerRates.Clear();Seen.Clear();Assembler.Reset();FriendlyTacticalRegistry.Current.ClearShared();_host=false;_hostPlayer=null;_epoch=0;_trustedHost=_discovering=_hadSession=false;_pendingText=null;_syncHelloAttempts=0;_nextHello=_nextState=_nextLease=0;_manager=null;_serverHandler=_clientHandler=null;_mission=_faction=0;}
  internal static void Shutdown(){var server=_serverHandler;var client=_clientHandler;Reset();try{server?.UnregisterHandler<OverwatchRadioWire112>();client?.UnregisterHandler<OverwatchRadioWire112>();}catch{} _serverHandler=_clientHandler=null;_cfg=null;}
 }
 [HarmonyPatch] internal static class MpDiscoveryServerPatch {
  static System.Reflection.MethodBase TargetMethod()=>typeof(NuclearOption.Chat.ChatManager).GetMethods(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.DeclaredOnly).First(x=>x.Name.StartsWith("UserCode_CmdSendChatMessage_"));
  static bool Prefix(string __0,INetworkPlayer __2){
   string voicePrefix=MultiplayerRadio.VoiceHello+" ";
   if(__0!=null&&__0.StartsWith(voicePrefix,StringComparison.Ordinal)){
    MultiplayerRadio.DiscoverTeamVoice(__2,__0.Substring(voicePrefix.Length));
    return false;
   }
   string prefix=MultiplayerRadio.Hello+" ";if(__0==null||!__0.StartsWith(prefix,StringComparison.Ordinal)||__0.Length>prefix.Length+64)return true;return !MultiplayerRadio.DiscoveryRequest(__2,__0.Substring(prefix.Length));}
 }
 [HarmonyPatch] internal static class MpDiscoveryClientPatch {
  static System.Reflection.MethodBase TargetMethod()=>typeof(NuclearOption.Chat.ChatManager).GetMethods(System.Reflection.BindingFlags.Public|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.DeclaredOnly).First(x=>x.Name.StartsWith("UserCode_TargetReceiveMessage_"));
  static bool Prefix(string __1,NativePlayer __2){if(__1==MultiplayerRadio.VoiceReady)return !MultiplayerRadio.TeamVoiceDiscoveryResponse(__2);if(__1!=MultiplayerRadio.Ready)return true;return !MultiplayerRadio.DiscoveryResponse(__2);}
 }
}
