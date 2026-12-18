using System;
using System.Collections.Generic;
using Overwatch.Comms;
using UnityEngine;
namespace Overwatch.Game {
 internal static class RadioHudCompactView {
  internal sealed class Chip {internal string Text;internal bool Selected,Receiving,Enabled;}
  internal sealed class View {
   internal string Title,Badge,Speech,Context,Priority,Quiet;
   internal bool FocusMonitored;
   internal Chip[] Chips;
   internal readonly List<string> Details=new List<string>(3);
   internal int DetailRows=>Math.Max(1,(Details.Count+1)/2);
  }
  static readonly RadioNet[] Nets={RadioNet.Command,RadioNet.Tactical,RadioNet.Air,RadioNet.Tower,RadioNet.Hq};
  static string Short(RadioNet n)=>n==RadioNet.Command?"CMD":n==RadioNet.Tactical?"TAC":n==RadioNet.Air?"AIR":n==RadioNet.Hq?"HQ":"TWR";
  internal static View Build(RadioReceiveActivity activity,RadioNet selected,RadioNet transmit,bool transmitting,bool priority,Func<RadioNet,bool> monitored,float now){
   int count=activity.ActiveNets(now);var focus=activity.ForNet(selected,now);
   if(focus==null)foreach(var net in Nets){var entry=activity.ForNet(net,now);if(entry!=null&&(focus==null||entry.Token>focus.Token))focus=entry;}
   var view=new View{Title=((int)selected).ToString("00")+"  "+RadioHudView.Name(selected),Badge=transmitting?"TX":count>0?"RX "+count:"STBY",Priority=priority?"PRI ON":"PRI OFF",Chips=new Chip[5],
    Speech=transmitting?"TX  YOU":focus==null?"STANDBY":"RX  "+RadioHudView.Clean(focus.Speaker),Context=transmitting?RadioHudView.Name(transmit)+" NET":focus==null?"":RadioHudView.Name(focus.Net)+" NET"};
   if(selected==RadioNet.Tower&&TowerControlWorld.Available&&focus==null&&!transmitting){view.Speech=RadioHudView.Clean(RadioNetPanel.TowerDisplay,32);view.Context=TowerControlWorld.Current?.Approach==true?"APPROACH CONTROL":"LOCAL CONTROL";}
   view.FocusMonitored=!transmitting&&focus!=null&&focus.Net!=selected;
   bool anyMonitor=false;
   for(int i=0;i<Nets.Length;i++){
    var net=Nets[i];var entry=activity.ForNet(net,now);bool sel=net==selected,on=monitored(net),pri=net==RadioNet.Command&&priority;
    view.Chips[i]=new Chip{Text=Short(net)+" "+(sel?"SEL":entry!=null?"RX":on?"MON":pri?"PRI":"OFF"),Selected=sel,Receiving=entry!=null,Enabled=sel||on||pri};
    if(!sel&&(on||pri))anyMonitor=true;
    if(!sel&&entry!=null)view.Details.Add(Short(net)+" "+RadioHudView.Clean(entry.Speaker,18)+" "+Mathf.RoundToInt(entry.Level*100)+"%");
   }
   view.Quiet=anyMonitor?"MONITORED NETS STANDBY":"NO MONITORED NETS";
   return view;
  }
  internal static Rect Bounds(float width,float height,float scale,float centerX,float topY,int detailRows,bool task=false){
   float extra=detailRows>1?16:0,h=108+extra+(task?16:0);
   float s=Mathf.Clamp(scale,.65f,1.8f)*Mathf.Clamp(height/1080f,.8f,1.5f);
   s=Mathf.Min(s,Mathf.Max(.1f,(width-16)/470));s=Mathf.Min(s,Mathf.Max(.1f,(height-16)/h));
   // Grow upward when all three other nets speak, keeping the lower edge stable.
   return new Rect(Mathf.Clamp(width*Mathf.Clamp01(centerX)-235*s,8,Math.Max(8,width-470*s-8)),Mathf.Clamp(height*Mathf.Clamp01(topY)-(10+extra)*s,8,Math.Max(8,height-h*s-8)),470*s,h*s);
  }
 }
}
