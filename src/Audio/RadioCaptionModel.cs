using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Globalization;
using Overwatch.Comms;

namespace Overwatch.Audio {
 internal enum RadioCaptionKind {Speech,Transcript,Notice,TextOnly}
 internal sealed class RadioCaptionCard {
  internal int Id,Priority,Page,Pages;
  internal RadioNet Net;
  internal string Speaker,Text,Status;
  internal bool Primary,Monitored,Urgent,Live;
  internal float Alpha;
 }
 internal sealed class RadioCaptionPrompt {
  internal string Text,Label;
  internal float Until;
  internal int Source;
  internal bool CheckIn;
  internal TowerReadbackKind Kind;
 }
 internal sealed class RadioCaptionFrame {
  internal readonly List<RadioCaptionCard> Cards=new List<RadioCaptionCard>(4);
  internal readonly List<RadioCaptionPrompt> Prompts=new List<RadioCaptionPrompt>(5);
  internal bool Empty=>Cards.Count==0&&Prompts.Count==0;
 }
 internal static class RadioCaptionText {
  internal static string Clean(string text){
   if(string.IsNullOrWhiteSpace(text))return "";
   return Regex.Replace(text.Replace('\r',' ').Replace('\n',' ').Replace('\t',' '),@"\s+"," ").Trim();
  }
  internal static string[] Pages(string text,int limit){
   text=Clean(text);if(text.Length==0)return new string[0];limit=Math.Max(24,Math.Min(240,limit));
   var pages=new List<string>();var current=new StringBuilder();
   foreach(string raw in text.Split(' ')){
    var elements=StringInfo.GetTextElementEnumerator(raw);var pieces=new List<string>();var word=new StringBuilder();int length=0;
    while(elements.MoveNext()){word.Append(elements.GetTextElement());if(++length==limit){pieces.Add(word.ToString());word.Clear();length=0;}}
    if(word.Length>0)pieces.Add(word.ToString());
    foreach(string piece in pieces){
     if(current.Length>0&&current.Length+1+piece.Length>limit){pages.Add(current.ToString());current.Clear();}
     if(current.Length>0)current.Append(' ');current.Append(piece);
    }
   }
   if(current.Length>0)pages.Add(current.ToString());return pages.ToArray();
  }
  internal static int Words(string text)=>string.IsNullOrWhiteSpace(text)?0:text.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries).Length;
  internal static string NetName(RadioNet net)=>net==RadioNet.Command?"COMMAND":net==RadioNet.Tactical?"TAC":net==RadioNet.Air?"AIR/AIR":net==RadioNet.Tower?"TOWER":net==RadioNet.Hq?"HQ":"RADIO";
  internal static bool Urgent(RadioEventType type,int priority)=>priority>=100||type==RadioEventType.TowerGoAround||type==RadioEventType.TowerNuclearPanic||type==RadioEventType.BrokenArrowCall||type==RadioEventType.NuclearMassLaunch||type==RadioEventType.NavalSinking;
 }
 internal sealed class RadioCaptionModel {
  sealed class Entry {
   internal int Id,Priority;
   internal RadioNet Net;
   internal string Speaker,Text,FinalText;
   internal RadioCaptionKind Kind;
   internal float Start,Duration,Elapsed,Until;
   internal bool Live,Urgent,Interrupted;
   internal int Capacity;
   internal string[] Pages;
  }
  readonly List<Entry> _entries=new List<Entry>(10);
  readonly List<RadioCaptionPrompt> _prompts=new List<RadioCaptionPrompt>(5);
  int _serial;
  float _lastClock=float.NegativeInfinity;
  internal int Count=>_entries.Count;
  internal int PromptCount=>_prompts.Count;
  static bool Finite(float value)=>!float.IsNaN(value)&&!float.IsInfinity(value);
  static float Duration(float value)=>Finite(value)?Math.Max(.05f,Math.Min(300,value)):5;
  internal void Clear(){_entries.Clear();_prompts.Clear();_lastClock=float.NegativeInfinity;}
  void Prune(float now){
   if(!Finite(now))return;
   if(now<_lastClock){_entries.Clear();_prompts.Clear();}_lastClock=now;
   _entries.RemoveAll(x=>!x.Live&&now>x.Until);
   _prompts.RemoveAll(x=>now>x.Until);
  }
  int Next(){_serial=unchecked(_serial+1);if(_serial<=0)_serial=1;return _serial;}
  internal int Begin(RadioNet net,string speaker,string text,float now,float duration,int priority=0,bool urgent=false,RadioCaptionKind kind=RadioCaptionKind.Speech){
   if(!Finite(now)||string.IsNullOrWhiteSpace(text))return 0;Prune(now);
   if(kind!=RadioCaptionKind.Speech)_entries.RemoveAll(x=>x.Kind==kind);
   _entries.RemoveAll(x=>!x.Live&&x.Net==net&&x.Kind==kind);
   while(_entries.Count>=12){int discard=_entries.FindIndex(x=>!x.Live);if(discard<0)discard=0;int removed=_entries[discard].Id;_entries.RemoveAt(discard);_prompts.RemoveAll(x=>x.Source==removed&&float.IsPositiveInfinity(x.Until));}
   int id=Next();bool live=kind==RadioCaptionKind.Speech;
   _entries.Add(new Entry{Id=id,Net=net,Speaker=RadioCaptionText.Clean(speaker),Text=RadioCaptionText.Clean(text),Start=now,Duration=Duration(duration),
    Until=live?float.PositiveInfinity:now+Math.Max(2,Duration(duration)),Live=live,Kind=kind,Priority=priority,Urgent=urgent});return id;
  }
  internal void Progress(int id,float elapsed){
   var entry=_entries.FirstOrDefault(x=>x.Id==id);if(entry==null||!entry.Live||!Finite(elapsed))return;
   entry.Elapsed=Math.Max(0,Math.Min(entry.Duration,elapsed));
  }
  internal void End(int id,float now,bool interrupted=false){
   if(!Finite(now))return;var entry=_entries.FirstOrDefault(x=>x.Id==id);if(entry==null)return;
   if(interrupted){_entries.Remove(entry);_prompts.RemoveAll(x=>x.Source==id);return;}
   if(entry.Interrupted||!entry.Live)return;entry.Live=false;entry.Elapsed=entry.Duration;entry.Until=now+1.25f;
   foreach(var prompt in _prompts)if(prompt.Source==id)prompt.Until=now+45;
  }
  internal void Interrupt(int id,float now){
   if(!Finite(now))return;var entry=_entries.FirstOrDefault(x=>x.Id==id);if(entry==null||entry.Interrupted)return;
   string[] words=entry.Text.Split(' ');int spoken=(int)Math.Floor(words.Length*Math.Max(0,Math.Min(1,entry.Elapsed/entry.Duration)));
   entry.FinalText=spoken==0?"—":string.Join(" ",words.Take(spoken)).TrimEnd('.',',','!','?')+"—";
   entry.Live=false;entry.Interrupted=true;entry.Until=now+1.2f;_prompts.RemoveAll(x=>x.Source==id);
  }
  internal void Readback(TowerReadbackKind kind,string text,float now,int source=0){
   ClearReadback(kind);if(!Finite(now)||string.IsNullOrWhiteSpace(text))return;
   bool speaking=source!=0&&_entries.Any(x=>x.Id==source&&x.Live);
   _prompts.Add(new RadioCaptionPrompt{Kind=kind,Text=RadioCaptionText.Clean(text),Label="READ BACK",Until=speaking?float.PositiveInfinity:now+45,Source=source});
  }
  internal void ClearReadback(TowerReadbackKind kind)=>_prompts.RemoveAll(x=>!x.CheckIn&&x.Kind==kind);
  internal void Instruction(string text,float now){
   if(!Finite(now)||string.IsNullOrWhiteSpace(text))return;Prune(now);ClearInstruction();
   _prompts.Add(new RadioCaptionPrompt{CheckIn=true,Text=RadioCaptionText.Clean(text),Label="RADIO INSTRUCTION",Until=float.PositiveInfinity});
  }
  internal void ClearInstruction()=>_prompts.RemoveAll(x=>x.CheckIn);
  static void Pagination(Entry entry,int capacity){if(entry.Pages==null||entry.Capacity!=capacity){entry.Capacity=capacity;entry.Pages=RadioCaptionText.Pages(entry.Text,capacity);}}
  static int Page(Entry entry,float now){
   if(entry.Pages.Length<2)return 0;
   float elapsed=entry.Kind==RadioCaptionKind.Speech?entry.Elapsed:Math.Max(0,now-entry.Start);
   float ratio=Math.Max(0,Math.Min(.999999f,elapsed/entry.Duration));
   int words=entry.Pages.Sum(RadioCaptionText.Words),target=(int)(words*ratio),used=0;
   for(int i=0;i<entry.Pages.Length;i++){used+=RadioCaptionText.Words(entry.Pages[i]);if(target<used)return i;}return entry.Pages.Length-1;
  }
  internal RadioCaptionFrame Frame(float now,RadioNet selected,bool showMonitored=true,int capacity=128,int maximumCards=4){
   var frame=new RadioCaptionFrame();if(!Finite(now))return frame;Prune(now);maximumCards=Math.Max(1,Math.Min(4,maximumCards));
   foreach(var prompt in _prompts.OrderBy(x=>x.CheckIn?1:0))if(prompt.Source==0||!_entries.Any(x=>x.Id==prompt.Source&&x.Live))frame.Prompts.Add(prompt);
   var candidates=_entries.Where(x=>showMonitored||x.Net==selected||x.Kind==RadioCaptionKind.Notice).ToArray();
   var chosen=new List<Entry>(4);
   foreach(var entry in candidates.OrderByDescending(x=>x.Live&&x.Net==selected).ThenByDescending(x=>x.Live).ThenByDescending(x=>x.Kind==RadioCaptionKind.Speech).ThenByDescending(x=>x.Net==selected).ThenByDescending(x=>x.Priority).ThenByDescending(x=>x.Id)){
    if(chosen.Any(x=>x.Net==entry.Net))continue;chosen.Add(entry);if(chosen.Count==maximumCards)break;
   }
   foreach(var entry in chosen){
    Pagination(entry,capacity);int page=Page(entry,now);float alpha=entry.Live||float.IsPositiveInfinity(entry.Until)?1:Math.Max(0,Math.Min(1,(entry.Until-now)/.4f));
    string display=entry.FinalText==null?entry.Pages[page]:RadioCaptionText.Pages(entry.FinalText,capacity).Last();
    frame.Cards.Add(new RadioCaptionCard{Id=entry.Id,Net=entry.Net,Speaker=entry.Speaker,Text=display,Status=entry.Interrupted?"SIGNAL LOST":entry.Kind==RadioCaptionKind.TextOnly?"TEXT":entry.Kind==RadioCaptionKind.Transcript?"YOU":entry.Live?"RX":"",Page=entry.Interrupted?1:page+1,Pages=entry.Interrupted?1:entry.Pages.Length,
     Primary=frame.Cards.Count==0,Monitored=entry.Net!=selected&&entry.Net!=RadioNet.Auto,Urgent=entry.Urgent,Live=entry.Live,Priority=entry.Priority,Alpha=alpha});
   }return frame;
  }
  internal string LegacyText(float now){
   Prune(now);var text=new List<string>();text.AddRange(_entries.Select(x=>x.FinalText??x.Text));text.AddRange(_prompts.Select(x=>x.Text));return string.Join("\n",text);
  }
 }
}
