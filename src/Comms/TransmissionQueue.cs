using System;
using System.Collections.Generic;
using System.Linq;
namespace Overwatch.Comms
{
    internal struct PendingTransmission
    {
        public RadioRole Role;
        public RadioEventType Type;
        public string Text;
        public int Priority;
        public float CreatedAt;
        public float AvailableAt;
        public float ExpiresAt;
        public float DisplaySeconds;
        public uint SubjectId;
        public bool BypassStartupHold;
        public string RecordedVoice;
        public RadioNet Channel;
        public bool ReducedRoutine;
    }


    internal sealed class TransmissionQueue
    {
        const int Capacity=512,HistoryCapacity=2048;
        readonly List<PendingTransmission> pending=new List<PendingTransmission>();
        readonly Dictionary<string,float> textHistory=new Dictionary<string,float>(StringComparer.Ordinal);
        readonly Dictionary<RadioEventType,float> typeHistory=new Dictionary<RadioEventType,float>();
        readonly float retention;
        public TransmissionQueue(float duplicateWindowSeconds){retention=Math.Max(0,duplicateWindowSeconds)*2;}
        public int Count=>pending.Count;
        public PendingTransmission this[int index]=>pending[index];
        public bool Add(PendingTransmission item)
        {
            if(pending.Count>=Capacity)
            {
                int weakest=Enumerable.Range(0,pending.Count).OrderBy(i=>pending[i].Priority).ThenBy(i=>pending[i].CreatedAt).First();
                if(pending[weakest].Priority>=item.Priority)return false;
                pending.RemoveAt(weakest);
            }
            pending.Add(item);return true;
        }
        public void RemoveAt(int index)=>pending.RemoveAt(index);
        public int RemoveAll(Predicate<PendingTransmission> match)=>pending.RemoveAll(match);
        public void Clear()=>pending.Clear();
        /// <summary>Hot reload: recent call history (text and type), newest only, so the new copy does not repeat calls.</summary>
        internal void ExportHistory(float now,float maxAge,HotState state)
        {
            foreach(var e in textHistory)if(now-e.Value<=maxAge)state.Texts.Add(new HotState.TextCall{Text=e.Key,At=e.Value});
            foreach(var e in typeHistory)if(now-e.Value<=maxAge)state.Types.Add(new HotState.TypeCall{Type=(int)e.Key,At=e.Value});
        }
        internal void ImportHistory(HotState state)
        {
            foreach(var t in state.Texts)if(t.Text!=null&&textHistory.Count<HistoryCapacity)textHistory[t.Text]=t.At;
            foreach(var t in state.Types)typeHistory[(RadioEventType)t.Type]=t.At;
        }
        public void ClearDedupLog(){textHistory.Clear();typeHistory.Clear();}
        public bool IsOnCooldown(RadioEventType type,float now,float cooldownSeconds)=>cooldownSeconds>0&&typeHistory.TryGetValue(type,out float then)&&now<then+cooldownSeconds;
        public bool IsDuplicate(string text,float now,float duplicateWindowSeconds)=>duplicateWindowSeconds>0&&text!=null&&textHistory.TryGetValue(text,out float then)&&now<then+duplicateWindowSeconds;
        public void MarkQueued(string text,RadioEventType type,float now)
        {
            typeHistory[type]=now;
            if(text==null)return;
            if(textHistory.Count>=HistoryCapacity)
            {
                foreach(string key in textHistory.Where(e=>e.Value+retention<=now).Select(e=>e.Key).ToArray())textHistory.Remove(key);
                if(textHistory.Count>=HistoryCapacity)textHistory.Remove(textHistory.OrderBy(e=>e.Value).First().Key);
            }
            textHistory[text]=now;
        }
        public bool TrySelectNext(float now,Func<PendingTransmission,bool> isStale,Func<PendingTransmission,bool> shouldHold,Action<PendingTransmission> hold,out PendingTransmission next)
        {
            next=default;
            var eligible=new List<PendingTransmission>();
            var deferred=new List<PendingTransmission>();
            var held=new List<PendingTransmission>();
            foreach(var item in pending)
            {
                if(item.ExpiresAt<now||isStale?.Invoke(item)==true)continue;
                if(item.AvailableAt>now){deferred.Add(item);continue;}
                if(shouldHold?.Invoke(item)==true){held.Add(item);continue;}
                eligible.Add(item);
            }
            pending.Clear();pending.AddRange(deferred);
            var ordered=eligible.OrderByDescending(item=>item.Priority).ThenBy(item=>item.CreatedAt).ToArray();
            if(ordered.Length>0){next=ordered[0];pending.AddRange(ordered.Skip(1));}
            // Callbacks run after queue mutation so a callback may safely enqueue another call.
            foreach(var item in held)hold?.Invoke(item);
            return ordered.Length!=0;
        }
    }
}
