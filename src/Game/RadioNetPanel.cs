using System;
using Overwatch.Comms;
using UnityEngine;
namespace Overwatch.Game{
 internal static class RadioNetPanel{
  internal static bool Active,MonitorCommand=true,MonitorTactical,MonitorAir,MonitorFullCommand,MonitorTower,MonitorHq=true,Transmitting,Editing;
  internal static RadioNet Selected=RadioNet.Command,LastTransmit=RadioNet.Command,ReceiveNet;
  internal static string Station="Overwatch",ReceiveSpeaker;
  internal static readonly RadioReceiveActivity Activity=new RadioReceiveActivity();
  private static float _receiveUntil;
  internal static bool ReceivingActive=>Active&&ReceiveSpeaker!=null&&Time.time<_receiveUntil;
  private static int _receiveToken,_focusedToken,_towerId;
  private static string _towerName;
  internal static string TowerStation=>_towerName??"No local tower";
  internal static string TowerDisplay=>_towerName=="Carrier Control"?"Carrier Control":TowerControlWorld.Available?TowerControlWorld.Display:_towerName==null?"No local tower":TowerRadioNames.Spoken(_towerName);
  private static GUIStyle _heading,_detail,_small,_badge,_hud,_hudSmall;
  internal static bool CanReceive(RadioRole role,RadioEventType type,int priority)=>RadioNetPolicy.Receive(Active,Selected,MonitorCommand,role,type,priority,MonitorTactical,MonitorAir,MonitorFullCommand,MonitorTower,MonitorHq,Plugin.Cfg==null||Plugin.Cfg.RadioHqUrgentAlwaysHeard.Value);
  /// <summary>Why a heard line plays (selected, monitored, urgent, direct, player, system) under the current tuning.</summary>
  internal static string Why(RadioRole role,RadioEventType type,int priority)=>RadioNetPolicy.Why(Active,Selected,MonitorCommand,role,type,priority,MonitorTactical,MonitorAir,MonitorFullCommand,MonitorTower,MonitorHq,Plugin.Cfg==null||Plugin.Cfg.RadioHqUrgentAlwaysHeard.Value)??"system";
  internal static void Reset(){Activity.Clear();Active=Transmitting=MonitorTactical=MonitorAir=MonitorFullCommand=MonitorTower=Editing=false;MonitorCommand=MonitorHq=true;Selected=LastTransmit=RadioNet.Command;ReceiveNet=RadioNet.Auto;ReceiveSpeaker=null;Station="Overwatch";_towerId=0;_towerName=null;_receiveUntil=0;_receiveToken++;}
  /// <summary>Selects a net directly (plug-in API); ignored while transmitting, like the channel keys.</summary>
  internal static void Select(RadioNet net){if(!Transmitting&&net>=RadioNet.Command&&net<=RadioNet.Hq){Selected=net;LogTuning();}}
  internal static void Cycle(int direction){if(!Transmitting){Selected=RadioNetPolicy.Step(Selected,direction);LogTuning();}}
  private static void LogTuning(){Plugin.Log?.LogInfo("Radio channel: "+RadioNetPolicy.Name(Selected)+"; monitors CMD="+MonitorFullCommand+" TAC="+MonitorTactical+" AIR="+MonitorAir+" TOWER="+MonitorTower+" HQ="+MonitorHq+" PRI="+MonitorCommand);}
  internal static void SetMonitor(Config cfg,RadioNet net,bool value){
   if(cfg==null)return;
   if(net==RadioNet.Command){MonitorFullCommand=value;cfg.RadioFullCommandMonitor.Value=value;}
   else if(net==RadioNet.Tactical){MonitorTactical=value;cfg.RadioTacticalMonitor.Value=value;}
   else if(net==RadioNet.Air){MonitorAir=value;cfg.RadioAirMonitor.Value=value;}
   else if(net==RadioNet.Tower){MonitorTower=value;cfg.RadioTowerMonitor.Value=value;}
   else if(net==RadioNet.Hq){MonitorHq=value;cfg.RadioHqMonitor.Value=value;}
   if(Active)LogTuning();
  }
  internal static bool IsMonitored(RadioNet net)=>net==RadioNet.Command?MonitorFullCommand:net==RadioNet.Tactical?MonitorTactical:net==RadioNet.Air?MonitorAir:net==RadioNet.Tower?MonitorTower:net==RadioNet.Hq&&MonitorHq;
  internal static void ToggleSelectedMonitor(Config cfg){SetMonitor(cfg,Selected,!IsMonitored(Selected));}
  internal static void SetPriorityMonitor(Config cfg,bool value){if(cfg!=null){MonitorCommand=value;cfg.RadioCommandMonitor.Value=value;if(Active)LogTuning();}}
  internal static void Tick(Config cfg,Snapshot snapshot,bool ptt){
   RadioInputDiagnostics.Tick(cfg,snapshot!=null&&snapshot.InMission,ptt,RadioNetPolicy.Name(Selected));
   if(cfg==null||!cfg.Enabled.Value||!cfg.RadioNetsEnabled.Value||snapshot==null||!snapshot.InMission){if(Active)Reset();return;}
   bool newlyActive=!Active;Active=true;MonitorCommand=cfg.RadioCommandMonitor.Value;MonitorTactical=cfg.RadioTacticalMonitor.Value;MonitorAir=cfg.RadioAirMonitor.Value;MonitorFullCommand=cfg.RadioFullCommandMonitor.Value;MonitorTower=cfg.RadioTowerMonitor.Value;MonitorHq=cfg.RadioHqMonitor.Value;if(newlyActive)LogTuning();
   // A burst keeps its TX channel until release. Explicit station addressing may override it.
   if(ptt&&!Transmitting)LastTransmit=Selected;Transmitting=ptt;
   if(!RadioSettingsMenu.IsOpen&&!QuickRadioMenu.IsOpen){
    if(!ptt){if(RadioShortcut.Down(cfg.RadioChannelNext.Value))Cycle(1);else if(RadioShortcut.Down(cfg.RadioChannelPrevious.Value))Cycle(-1);}
    if(RadioShortcut.Down(cfg.RadioMonitorCommandToggle.Value))SetPriorityMonitor(cfg,!MonitorCommand);
    if(RadioShortcut.Down(cfg.RadioMonitorSelectedToggle.Value))ToggleSelectedMonitor(cfg);
   }
   // Nearest friendly base is a station hint, not a claim of a working RF link.
   if(TowerControlWorld.Available){
    var control=TowerControlWorld.Current;_towerId=control?.Site.Id??0;_towerName=control?.Key;
    foreach(var carrier in snapshot.FriendlyAirbases)if(carrier.IsCarrier&&GPos.Distance2D(snapshot.Player.Position,carrier.Position)<6000){_towerId=carrier.InstanceId;_towerName="Carrier Control";break;}
   } else {
   float best=float.PositiveInfinity,current=float.PositiveInfinity;AirbaseInfo nearest=default(AirbaseInfo);
   foreach(var b in snapshot.FriendlyAirbases){if(!TowerVoiceStation.Supports(b))continue;float d=GPos.Distance2D(snapshot.Player.Position,b.Position);if(b.InstanceId==_towerId)current=d;if(d<best){best=d;nearest=b;}}
   if(nearest.InstanceId!=0&&(_towerId==0||float.IsPositiveInfinity(current)||best+2000f<current)){_towerId=nearest.InstanceId;_towerName=PlayerClearanceRequest.Station(nearest);}
   else if(nearest.InstanceId==0){_towerId=0;_towerName=null;}
   }
   Station=Selected==RadioNet.Tower?TowerDisplay:Selected==RadioNet.Command?"Overwatch":Selected==RadioNet.Tactical?"Ground coordination":Selected==RadioNet.Hq?"Headquarters":"Friendly aircraft";
  }
  internal static void Addressed(VoiceStation station){if(Active)LastTransmit=RadioNetPolicy.Transmit(Selected,station);}
  internal static string SpeakerName(RadioRole role,string text,Snapshot snapshot,uint subjectId=0){
   if(role==RadioRole.Awacs)return "Overwatch";
   if(role==RadioRole.Tower)return TowerDisplay;
   if(role!=RadioRole.Game)return "Radio";
   if(subjectId!=0){string subject=FriendlyTacticalRegistry.Current.UnitCallsign(subjectId);if(!string.IsNullOrEmpty(subject))return subject;}
   // Resolve only a callsign in the speaker's opening sentence, not later target mentions.
   string opening=text??"";int end=opening.IndexOf('.');if(end>=0)opening=opening.Substring(0,end);
   if(opening.Length>120)opening=opening.Substring(0,120);
   if(snapshot!=null)foreach(var u in snapshot.UnitLifecycles){if(!u.IsFriendly||u.IsPlayer)continue;string name=FriendlyTacticalRegistry.Current.UnitCallsign(u.Id);if(!string.IsNullOrEmpty(name)&&VoiceIntentParser.ContainsSpokenCallsign(opening,name))return name;}
   foreach(var g in FriendlyTacticalRegistry.Current.Groups)if(VoiceIntentParser.ContainsSpokenCallsign(opening,g.Callsign))return g.Callsign;
   return "Friendly unit";
  }
  internal static int Receiving(RadioRole role,RadioEventType type,int priority,float duration,string text=null,uint subjectId=0){
   return BeginReceiving(RadioNetPolicy.For(role,type),(type==RadioEventType.CommandAuthorization||type==RadioEventType.CommandMission?"Command":SpeakerName(role,text,RadioRuntime.RecognitionSnapshot,subjectId)),Time.time,duration);
  }
  internal static int BeginReceiving(RadioNet net,string speaker,float now,float duration){if(!Active)return 0;ReceiveNet=net;ReceiveSpeaker=speaker;_receiveUntil=now+Math.Max(0,duration);_focusedToken=++_receiveToken;Activity.Begin(_focusedToken,net,speaker,now,duration);return _focusedToken;}
  internal static void FocusReceiving(int token,RadioRole role,RadioEventType type,string text,float remaining){if(!Active||token==0)return;_focusedToken=token;ReceiveNet=RadioNetPolicy.For(role,type);ReceiveSpeaker=Activity.Find(token)?.Speaker??(type==RadioEventType.CommandAuthorization||type==RadioEventType.CommandMission?"Command":SpeakerName(role,text,RadioRuntime.RecognitionSnapshot));_receiveUntil=Time.time+remaining;Activity.Refresh(token,Time.time,remaining);}
  internal static void SetReceiveLevel(int token,float level)=>Activity.Level(token,level);
  internal static void EndReceiving(int token){Activity.End(token);if(token!=0&&token==_focusedToken){_receiveUntil=0;ReceiveSpeaker=null;ReceiveNet=RadioNet.Auto;}}
  internal static Rect Bounds(float width,float height,float scale,float x,float y,bool expanded=false){
   float size=Mathf.Clamp(scale,.65f,1.8f)*Mathf.Clamp(height/1080f,.8f,1.5f);
   size=Mathf.Min(size,Mathf.Max(.1f,(width-16f)/356f));size=Mathf.Min(size,Mathf.Max(.1f,(height-16f)/(expanded?188f:116f)));
   float w=356*size,h=(expanded?188:116)*size;return new Rect(8+Mathf.Clamp01(x)*Mathf.Max(0,width-w-16),8+Mathf.Clamp01(y)*Mathf.Max(0,height-h-16),w,h);
  }
  private static string Safe(string value){if(string.IsNullOrEmpty(value))return "";return value.Replace("<","").Replace(">","").Replace("\n"," ").Replace("\r"," ");}
  private static void Styles(){if(_heading!=null)return;_heading=new GUIStyle(GUI.skin.label){fontSize=14,fontStyle=FontStyle.Bold,clipping=TextClipping.Clip,richText=false};_detail=new GUIStyle(GUI.skin.label){fontSize=12,clipping=TextClipping.Clip,richText=false};_small=new GUIStyle(_detail){fontSize=10};_badge=new GUIStyle(_detail){alignment=TextAnchor.MiddleCenter,fontStyle=FontStyle.Bold};}
  private static void Text(Rect rect,string text,GUIStyle style,Color color){GUI.color=color;GUI.Label(rect,text,style);}
  private static void Fill(Rect rect,Color color){GUI.color=color;GUI.DrawTexture(rect,Texture2D.whiteTexture);}
  private static void Monitor(Config cfg,RadioNet net,string label,bool on,Rect rect,bool edit){
   var entry=Activity.ForNet(net,Time.time);bool rx=entry!=null,selected=net==Selected;
   Fill(rect,rx?new Color(.15f,.3f,.22f,.98f):on?new Color(.12f,.2f,.16f,.95f):new Color(.06f,.1f,.1f,.95f));
   string state=rx?(entry.Level<.99f?Mathf.RoundToInt(entry.Level*100)+"%":"RX"):on?"MON":selected?"SEL":"OFF";
   if(net==RadioNet.Auto)state=on?"ON":"OFF";
   Text(rect,label+" "+state,_small,rx?new Color(.78f,.98f,.66f):on||selected?new Color(.65f,.81f,.72f):new Color(.42f,.53f,.49f));
   if(selected)Fill(new Rect(rect.x,rect.yMax-2,rect.width,2),new Color(.72f,.93f,.61f));
  }
  private static string ShortNet(RadioNet net)=>net==RadioNet.Command?"CMD":net==RadioNet.Tactical?"TAC":net==RadioNet.Air?"AIR":net==RadioNet.Hq?"HQ":"TWR";
  private static void HudText(Rect rect,string text,Color color,bool small=false){
   // A small shadow keeps transparent lettering readable over bright cloud and terrain.
   Text(new Rect(rect.x+1,rect.y+1,rect.width,rect.height),text,small?_hudSmall:_hud,new Color(0,.05f,0,.7f));
   Text(rect,text,small?_hudSmall:_hud,color);
  }
  private static void HudOutline(Rect r,Color color){Fill(new Rect(r.x,r.y,r.width,1),color);Fill(new Rect(r.x,r.yMax-1,r.width,1),color);Fill(new Rect(r.x,r.y,1,r.height),color);Fill(new Rect(r.xMax-1,r.y,1,r.height),color);}
  private static void DrawHud(Config cfg){
   if(Event.current!=null&&Event.current.type!=EventType.Repaint)return;
   if(_hud==null){
    _hud=new GUIStyle(GUI.skin.label){fontSize=14,fontStyle=FontStyle.Normal,clipping=TextClipping.Clip,richText=false,padding=new RectOffset(0,0,0,0),alignment=TextAnchor.MiddleLeft};
    try{_hud.font=Font.CreateDynamicFontFromOSFont("Consolas",14);}catch{_hud.font=GUI.skin.font;}
    _hudSmall=new GUIStyle(_hud){fontSize=11};
   }
   var view=RadioHudCompactView.Build(Activity,Selected,LastTransmit,Transmitting,MonitorCommand,IsMonitored,Time.time);
   int detailRows=cfg.RadioPanelExpanded.Value?5:view.DetailRows;
   var bounds=RadioHudCompactView.Bounds(Screen.width,Screen.height,cfg.RadioPanelScale.Value,cfg.RadioHudX.Value,cfg.RadioHudY.Value+cfg.RadioHudOffsetY.Value,detailRows,PlayerTaskFeedback.Text!=null);
   var oldColor=GUI.color;var oldMatrix=GUI.matrix;bool oldEnabled=GUI.enabled;
   try{
    float scale=bounds.width/470f;
    GUI.matrix=oldMatrix*Matrix4x4.TRS(new Vector3(bounds.x,bounds.y,0),Quaternion.identity,new Vector3(scale,scale,1));
    var bright=new Color(.38f,1f,.48f,.96f);var dim=new Color(.32f,.72f,.40f,.78f);
    var monitored=new Color(.35f,.75f,1f,.98f);var monitorRx=new Color(1f,.36f,.32f,1f);
    HudOutline(new Rect(0,0,470,108+(detailRows-1)*16+(PlayerTaskFeedback.Text!=null?16:0)),bright);
    HudText(new Rect(12,6,295,18),view.Title+(RadioReceptionWorld.Enabled?"  "+RadioReceptionWorld.SignalLabel(Selected):""),RadioReceptionWorld.Quality(Selected)<.4f?new Color(1f,.6f,.25f,1):bright);
    HudOutline(new Rect(320,7,56,17),bright);HudText(new Rect(325,6,48,18),view.Badge,bright,true);
    var priorityColor=!MonitorCommand?dim:Selected==RadioNet.Command?bright:Activity.ForNet(RadioNet.Command,Time.time)!=null?monitorRx:monitored;
    HudOutline(new Rect(388,7,70,17),priorityColor);HudText(new Rect(394,6,62,18),view.Priority,priorityColor,true);
    HudText(new Rect(12,26,274,18),view.Speech,view.Speech=="STANDBY"?dim:view.FocusMonitored?monitorRx:bright);
    HudText(new Rect(290,26,168,18),view.Context,view.FocusMonitored?monitorRx:dim,true);
    Fill(new Rect(12,46,446,1),dim);
    for(int i=0;i<view.Chips.Length;i++){
     var chip=view.Chips[i];float left=12+i*90;
     HudText(new Rect(left,49,88,17),chip.Text,chip.Selected?bright:chip.Receiving?monitorRx:chip.Enabled?monitored:dim,true);
     if(chip.Selected)Fill(new Rect(left,65,chip.Text.Length*6.6f,1),bright);
    }
    if(cfg.RadioPanelExpanded.Value){int row=0;foreach(RadioNet net in new[]{RadioNet.Command,RadioNet.Tactical,RadioNet.Air,RadioNet.Tower,RadioNet.Hq}){
     var entry=Activity.ForNet(net,Time.time);float top=70+row++*16;bool selected=net==Selected;var tint=selected?bright:entry!=null?monitorRx:IsMonitored(net)?monitored:dim;
     HudText(new Rect(12,top,48,17),ShortNet(net),tint,true);
     HudText(new Rect(64,top,310,17),entry==null?"STANDBY":RadioHudView.Clean(entry.Speaker,44),tint,true);
     HudText(new Rect(378,top,80,17),entry!=null?Mathf.RoundToInt(entry.Level*100)+"%":selected?"SELECTED":IsMonitored(net)?"MONITOR":"OFF",tint,true);
    }}
    else if(view.Details.Count==0)HudText(new Rect(12,70,446,17),view.Quiet,view.Quiet=="MONITORED NETS STANDBY"?monitored:dim,true);
    else for(int i=0;i<view.Details.Count;i++)HudText(new Rect(12+(i%2)*224,70+(i/2)*16,222,17),view.Details[i],monitorRx,true);
    if(PlayerTaskFeedback.Text!=null)HudText(new Rect(12,104+(detailRows-1)*16,446,17),PlayerTaskFeedback.Text,bright,true);
    if(RadioReceptionWorld.Enabled||Selected==RadioNet.Tower&&TowerControlWorld.Available)HudText(new Rect(12,88+(detailRows-1)*16,446,17),RadioHudView.Clean((Selected==RadioNet.Tower&&TowerControlWorld.Available?(TowerControlWorld.Guidance??TowerDisplay):RadioReceptionWorld.ConnectionLabel(Selected))+(MultiplayerRadio.ShowStatus?" | "+MultiplayerRadio.Status:""),74),RadioReceptionWorld.Quality(Selected)<.4f?new Color(1f,.6f,.25f,1):dim,true);
   }finally{GUI.color=oldColor;GUI.matrix=oldMatrix;GUI.enabled=oldEnabled;}
  }
  internal static void Draw(){
   if(HeadsetRadioSurface.Active)return;
   var cfg=Plugin.Cfg;if(!Active||cfg==null||!cfg.RadioNetDisplay.Value)return;
   var camera=CameraStateManager.i;
   if(camera==null||!(camera.currentState is CameraCockpitState)||!(camera.followingUnit is Aircraft aircraft)||!GameManager.IsLocalAircraft(aircraft)||DynamicMap.mapMaximized)return;
   if(cfg.RadioHudStyle.Value){DrawHud(cfg);return;}
   Styles();var oldColor=GUI.color;var oldMatrix=GUI.matrix;bool oldEnabled=GUI.enabled;
   try{
    Rect bounds=Bounds(Screen.width,Screen.height,cfg.RadioPanelScale.Value,cfg.RadioPanelX.Value,cfg.RadioPanelY.Value,cfg.RadioPanelExpanded.Value);float scale=bounds.width/356f;
    GUI.matrix=oldMatrix*Matrix4x4.TRS(new Vector3(bounds.x,bounds.y,0),Quaternion.identity,new Vector3(scale,scale,1));
    int receivers=Activity.ActiveNets(Time.time);bool rx=receivers>0;float panelHeight=cfg.RadioPanelExpanded.Value?188:116;
    var pale=new Color(.83f,.92f,.87f);var dim=new Color(.51f,.65f,.61f);var green=new Color(.72f,.93f,.61f);var amber=new Color(1f,.74f,.31f);
    Fill(new Rect(0,0,356,panelHeight),new Color(.025f,.055f,.052f,.94f));Fill(new Rect(0,0,3,panelHeight),Transmitting?amber:rx?green:new Color(.25f,.4f,.34f));
    Text(new Rect(14,6,235,17),"OVERWATCH / RADIO",_small,dim);
    Text(new Rect(14,23,273,24),((int)Selected).ToString("00")+"  "+RadioNetPolicy.Name(Selected)+(IsMonitored(Selected)?"  [MON]":""),_heading,pale);
    Fill(new Rect(295,23,48,22),new Color(.12f,.2f,.16f));Text(new Rect(295,23,48,22),Transmitting?"TX":rx?"RX "+receivers:"STBY",_badge,Transmitting?amber:rx?green:dim);
    Text(new Rect(14,48,328,18),(RadioReceptionWorld.Enabled?RadioReceptionWorld.SignalLabel(Selected)+" · "+RadioHudView.Clean(RadioReceptionWorld.ConnectionLabel(Selected),30)+"  ":"")+Safe(Station),_detail,dim);
    Monitor(cfg,RadioNet.Command,"CMD",MonitorFullCommand,new Rect(14,71,52,18),false);
    Monitor(cfg,RadioNet.Tactical,"TAC",MonitorTactical,new Rect(70,71,52,18),false);
    Monitor(cfg,RadioNet.Air,"AIR",MonitorAir,new Rect(126,71,52,18),false);
    Monitor(cfg,RadioNet.Tower,"TWR",MonitorTower,new Rect(182,71,52,18),false);
    Monitor(cfg,RadioNet.Hq,"HQ",MonitorHq,new Rect(238,71,48,18),false);
    Monitor(cfg,RadioNet.Auto,"PRI",MonitorCommand,new Rect(290,71,53,18),false);
    var focused=Activity.Find(_focusedToken);if(focused==null||focused.Until<=Time.time){focused=Activity.ForNet(Selected,Time.time);if(focused==null)foreach(RadioNet net in new[]{RadioNet.Command,RadioNet.Tactical,RadioNet.Air,RadioNet.Tower,RadioNet.Hq}){focused=Activity.ForNet(net,Time.time);if(focused!=null)break;}}
    string activity=Transmitting?"TX / "+RadioNetPolicy.Name(LastTransmit):rx?ShortNet(focused==null?ReceiveNet:focused.Net)+" / "+Safe(focused==null?ReceiveSpeaker:focused.Speaker)+(receivers>1?"  +"+(receivers-1)+" nets":""):"READY / "+cfg.RadioChannelPrevious.Value+"  |  "+cfg.RadioChannelNext.Value;
    Text(new Rect(14,94,328,17),activity,_small,Transmitting?amber:rx?green:dim);
    if(cfg.RadioPanelExpanded.Value){int row=0;foreach(RadioNet net in new[]{RadioNet.Command,RadioNet.Tactical,RadioNet.Air,RadioNet.Tower,RadioNet.Hq}){var entry=Activity.ForNet(net,Time.time);if(entry==null)continue;float top=113+row++*14;Text(new Rect(14,top,37,14),ShortNet(net),_small,dim);Text(new Rect(53,top,232,14),Safe(entry.Speaker),_small,entry.Level<.99f?dim:pale);Text(new Rect(293,top,50,14),Mathf.RoundToInt(entry.Level*100)+"%",_small,entry.Level<.99f?amber:green);}}


   }finally{GUI.color=oldColor;GUI.matrix=oldMatrix;GUI.enabled=oldEnabled;}
  }
 }
}
namespace Overwatch.Game{
 /// <summary>Applies plug-in radio requests through the same panel code the player's buttons use.</summary>
 internal sealed class RadioNetPanelTuning:Overwatch.Api.ITuningTarget{
  internal static readonly RadioNetPanelTuning Instance=new RadioNetPanelTuning();
  public bool Transmitting=>RadioNetPanel.Transmitting;
  public void SetMonitor(RadioNet net,bool on)=>RadioNetPanel.SetMonitor(Plugin.Cfg,net,on);
  public void Select(RadioNet net)=>RadioNetPanel.Select(net);
 }
}
