using System;
using System.Collections.Generic;

namespace Overwatch.Api
{
    /// <summary>
    /// Tracks the onDone callback of each API line so it fires exactly once: true when the line was played to the end,
    /// false when it was dropped, not audible, caption-only, interrupted or failed. Lines are matched by their text,
    /// first in first out. Pure logic with no game types; every method must be called on the main thread, which is
    /// also the thread the callbacks run on.
    /// </summary>
    internal sealed class SpeakCompletion
    {
        /// <summary>Seconds a line may wait (director queue, speech synthesis, audio lane) before it counts as dropped.</summary>
        internal const double WaitSeconds = 30, PlaySeconds = 120;

        private sealed class Entry { internal string Text; internal Action<bool> Done; internal bool Started; internal double Deadline; }
        private readonly List<Entry> _entries = new List<Entry>();
        private double _now;
        internal Action<Exception> OnError;
        internal int Count { get { return _entries.Count; } }

        /// <summary>Time moves on by the radio clock (frozen while the game is paused); lines past their limit are dropped.</summary>
        internal void Advance(double seconds)
        {
            if (seconds > 0) _now += seconds;
            Sweep();
        }

        internal void Register(string text, Action<bool> done)
        {
            if (done == null) return;
            _entries.Add(new Entry { Text = text ?? "", Done = done, Deadline = _now + WaitSeconds });
        }

        /// <summary>The line began to play.</summary>
        internal void Started(string text)
        {
            var e = Find(text, false);
            if (e != null) { e.Started = true; e.Deadline = _now + PlaySeconds; }
        }

        /// <summary>A line that was playing ended: completed is true for a natural end, false when it was cut off.</summary>
        internal void Ended(string text, bool completed)
        {
            var e = Find(text, true) ?? Find(text, false);
            if (e != null) Fire(e, completed && e.Started);
        }

        /// <summary>The line will not be played (not audible, replaced, congestion, caption-only, synthesis failed).</summary>
        internal void Dropped(string text)
        {
            var e = Find(text, false);
            if (e != null) Fire(e, false);
        }

        /// <summary>Drops every line that is still waiting; lines already playing are left to finish or be cut.</summary>
        internal void DropWaiting()
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (!_entries[i].Started) { var e = _entries[i]; Fire(e, false); }
        }

        /// <summary>Fires false for every line that has waited or played longer than its limit.</summary>
        private void Sweep()
        {
            for (int i = _entries.Count - 1; i >= 0; i--)
                if (i < _entries.Count && _entries[i].Deadline <= _now) Fire(_entries[i], false);
        }

        /// <summary>Mission end or reset: every open line is dropped.</summary>
        internal void DropAll()
        {
            for (int i = _entries.Count - 1; i >= 0; i--) if (i < _entries.Count) Fire(_entries[i], false);
        }

        private Entry Find(string text, bool started)
        {
            string t = text ?? "";
            foreach (var e in _entries) if (e.Started == started && e.Text == t) return e;
            return null;
        }

        private void Fire(Entry e, bool completed)
        {
            if (!_entries.Remove(e)) return; // already fired
            try { e.Done(completed); } catch (Exception ex) { OnError?.Invoke(ex); }
        }
    }
}
