using System;
using System.Collections.Generic;
using Overwatch.Comms;
using UnityEngine;

namespace Overwatch.Game {
 internal static class RadioHudView {
  internal sealed class Row {
   internal RadioNet Net;
   internal string Prefix,Channel,State,Speaker,Level;
   internal bool Selected,Receiving;
  }
  static readonly RadioNet[] Nets={RadioNet.Command,RadioNet.Tactical,RadioNet.Air,RadioNet.Tower,RadioNet.Hq};
  internal static string Name(RadioNet net)=>net==RadioNet.Command?"COMMAND":net==RadioNet.Tactical?"TAC":net==RadioNet.Air?"AIR/AIR":net==RadioNet.Tower?"TOWER":net==RadioNet.Hq?"HQ":"RADIO";
  internal static string Clean(string value,int limit=25){
   string text=(value??"").Replace("<","").Replace(">","").Replace('\n',' ').Replace('\r',' ').ToUpperInvariant();
   return text.Length>limit?text.Substring(0,Math.Max(0,limit-3))+"...":text;
  }
  internal static List<Row> Rows(RadioReceiveActivity activity,RadioNet selected,RadioNet transmit,bool transmitting,bool priority,Func<RadioNet,bool> monitored,float now){
   var rows=new List<Row>(4);
   var main=activity.ForNet(selected,now);
   rows.Add(new Row{Net=selected,Prefix="COM",Channel=Name(selected),Selected=true,Receiving=main!=null,
    State=transmitting?"TX":main!=null?"RX":"STBY",Speaker=transmitting?(transmit==selected?"YOU":"YOU / "+Name(transmit)):main!=null?Clean(main.Speaker):"",
    Level=priority?"PRI":""});
   foreach(var net in Nets){
    if(net==selected)continue;
    var entry=activity.ForNet(net,now);bool full=monitored(net),pri=net==RadioNet.Command&&priority&&!full;
    if(!full&&!pri&&entry==null)continue;
    rows.Add(new Row{Net=net,Prefix=pri?"PRI":"MON",Channel=Name(net),State=entry==null?"STBY":"RX",Speaker=entry==null?"":Clean(entry.Speaker),Receiving=entry!=null,
     Level=entry==null?"":Mathf.RoundToInt(entry.Level*100)+"%"});
   }
   return rows;
  }
  internal static Rect Bounds(float width,float height,float scale,float centerX,float topY,int rows){
   float s=Mathf.Clamp(scale,.65f,1.8f)*Mathf.Clamp(height/1080f,.8f,1.5f);
   float h=20*Math.Max(1,Math.Min(4,rows))+4;
   s=Mathf.Min(s,Mathf.Max(.1f,(width-16)/470f));s=Mathf.Min(s,Mathf.Max(.1f,(height-16)/h));
   float w=470*s;h*=s;
   return new Rect(Mathf.Clamp(width*Mathf.Clamp01(centerX)-w/2,8,Math.Max(8,width-w-8)),Mathf.Clamp(height*Mathf.Clamp01(topY),8,Math.Max(8,height-h-8)),w,h);
  }
 }
}
