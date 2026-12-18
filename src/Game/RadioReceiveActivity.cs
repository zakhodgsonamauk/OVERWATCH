using System;using System.Collections.Generic;using Overwatch.Comms;
namespace Overwatch.Game {
 internal sealed class RadioReceiveActivity {
  internal sealed class Entry {internal int Token;internal RadioNet Net;internal string Speaker;internal float Until,Level=1;}
  readonly Dictionary<int,Entry> _entries=new Dictionary<int,Entry>();
  internal void Clear()=>_entries.Clear();
  internal void Begin(int token,RadioNet net,string speaker,float now,float duration){
   if(token==0||net<RadioNet.Command||net>RadioNet.Hq||float.IsNaN(now)||float.IsInfinity(now)||float.IsNaN(duration)||float.IsInfinity(duration)||duration<=0)return;
   if(_entries.Count>=16){int oldest=0;float time=float.PositiveInfinity;foreach(var pair in _entries)if(pair.Value.Until<time){oldest=pair.Key;time=pair.Value.Until;}_entries.Remove(oldest);}
   _entries[token]=new Entry{Token=token,Net=net,Speaker=speaker,Until=now+duration};
  }
  internal void End(int token)=>_entries.Remove(token);
  internal void Level(int token,float level){if(_entries.TryGetValue(token,out var e))e.Level=float.IsNaN(level)||float.IsInfinity(level)?0:Math.Max(0,Math.Min(1,level));}
  internal void Refresh(int token,float now,float remaining){if(_entries.TryGetValue(token,out var e)&&remaining>0&&!float.IsNaN(remaining)&&!float.IsInfinity(remaining))e.Until=now+remaining;}
  internal Entry ForNet(RadioNet net,float now){Entry result=null;foreach(var e in _entries.Values)if(e.Net==net&&e.Until>now&&(result==null||e.Token>result.Token))result=e;return result;}
  internal Entry Find(int token)=>_entries.TryGetValue(token,out var e)?e:null;
  internal int ActiveNets(float now){int mask=0,count=0;foreach(var e in _entries.Values)if(e.Until>now)mask|=1<<(int)e.Net;for(int i=1;i<=5;i++)if((mask&(1<<i))!=0)count++;return count;}
 }
}
