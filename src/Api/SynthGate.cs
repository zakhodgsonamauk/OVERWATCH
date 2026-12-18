using System;
using System.Collections.Generic;
using System.Threading;

namespace Overwatch.Api
{
    /// <summary>Decides when synthetic speech may be used. The voice probe runs on a background thread and never blocks
    /// the caller; until it finishes, synthesis counts as unavailable (caption only). Three failed renders in a row
    /// switch it off for the session. Pure logic: the probe and the logger are injected.</summary>
    internal sealed class SynthGate
    {
        internal const int MaxConsecutiveFailures = 3;
        private readonly Func<List<string>> _probe;
        private readonly Action<string> _log;
        private readonly object _lock = new object();
        private int _state; // 0 idle, 1 probing, 2 finished
        private List<string> _installed;
        private int _failures;
        private bool _off, _firstFailureLogged;

        internal SynthGate(Func<List<string>> probe, Action<string> log) { _probe = probe; _log = log ?? (_ => { }); }

        /// <summary>Starts the probe once, on a background thread. Returns at once.</summary>
        internal void Start()
        {
            lock (_lock) { if (_state != 0) return; _state = 1; }
            var thread = new Thread(() =>
            {
                List<string> found = null;
                try { found = _probe(); }
                catch (Exception e) { _log("Synthetic voice unavailable (" + e.GetType().Name + ": " + e.Message + "); lines without a recording stay caption-only."); }
                lock (_lock) { _installed = found; _state = 2; }
            }) { IsBackground = true, Name = "Overwatch synthetic voice probe" };
            thread.Start();
        }

        internal bool Ready { get { lock (_lock) return _state == 2; } }
        internal bool Off { get { lock (_lock) return _off; } }

        /// <summary>Installed voices, or null while the probe is running, failed, found none, or synthesis was switched off.</summary>
        internal List<string> Voices { get { lock (_lock) return _state == 2 && !_off && _installed != null && _installed.Count > 0 ? _installed : null; } }

        internal void RenderSucceeded() { lock (_lock) _failures = 0; }

        internal void RenderFailed(string reason)
        {
            bool logFirst = false, logOff = false;
            lock (_lock)
            {
                if (!_firstFailureLogged) { _firstFailureLogged = true; logFirst = true; }
                if (++_failures >= MaxConsecutiveFailures && !_off) { _off = true; logOff = true; }
            }
            if (logFirst) _log("Synthetic voice failed: " + reason);
            if (logOff) _log("Synthetic voice switched off for this session after " + MaxConsecutiveFailures + " failures in a row; lines stay caption-only.");
        }
    }
}
