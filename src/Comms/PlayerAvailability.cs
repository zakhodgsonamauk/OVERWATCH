using System;
using System.Text.RegularExpressions;

namespace Overwatch.Comms
{
    /// <summary>What the player said or did that says whether they can take a task.</summary>
    internal enum AvailabilityEvent { None, Winchester, Bingo, ReturnToBase, Landed, CheckIn, AvailableForTasking, Takeoff }

    /// <summary>Pure rules for the public PlayerAvailabilityChanged event: phrase to event, event to (available, reason).</summary>
    internal static class PlayerAvailabilityPolicy
    {
        static readonly Regex BingoWord = new Regex(@"\bbingo\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Available = new Regex(@"\b(available|ready|standing by|open) (for|to take|to accept) (a )?(new )?(task|tasks|tasking|mission|missions)\b|\bavailable for taskings?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Negated = new Regex(@"\b(not|no longer|negative|unable|cannot|can t|cant)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>"Available for tasking" and close wordings, unless negated ("not available for tasking").</summary>
        internal static bool IsAvailableForTasking(string text)
        { return !string.IsNullOrEmpty(text) && Available.IsMatch(text) && !Negated.IsMatch(text); }

        /// <summary>Winchester and return-to-base reports become "bingo" when the player said bingo.</summary>
        internal static AvailabilityEvent Refine(AvailabilityEvent e, string text)
        {
            if ((e == AvailabilityEvent.Winchester || e == AvailabilityEvent.ReturnToBase) && !string.IsNullOrEmpty(text) && BingoWord.IsMatch(text)) return AvailabilityEvent.Bingo;
            return e;
        }

        internal static bool Map(AvailabilityEvent e, out bool available, out string reason)
        {
            available = true; reason = null;
            switch (e)
            {
                case AvailabilityEvent.Winchester: available = false; reason = "winchester"; return true;
                case AvailabilityEvent.Bingo: available = false; reason = "bingo"; return true;
                case AvailabilityEvent.ReturnToBase: available = false; reason = "rtb"; return true;
                case AvailabilityEvent.Landed: available = false; reason = "landed"; return true;
                case AvailabilityEvent.CheckIn: reason = "checkin"; return true;
                case AvailabilityEvent.AvailableForTasking: reason = "available"; return true;
                case AvailabilityEvent.Takeoff: reason = "takeoff"; return true;
                default: return false;
            }
        }
    }

    /// <summary>Remembers the player's availability and raises the event once per change. The player starts available.</summary>
    internal sealed class PlayerAvailabilityTracker
    {
        internal const double GroundedHoldSeconds = 3;
        bool _available = true;
        bool _haveGround, _grounded, _pendingGrounded; double _pendingSince = double.NaN;
        internal Action<string, bool, string> Raise;
        internal bool Available { get { return _available; } }

        /// <summary>Returns true when the state changed and the event was raised.</summary>
        internal bool Set(string callsign, bool available, string reason)
        {
            if (_available == available) return false;
            _available = available;
            Raise?.Invoke(callsign, available, reason);
            return true;
        }

        internal bool Observe(string callsign, AvailabilityEvent e, string text)
        {
            e = PlayerAvailabilityPolicy.Refine(e, text);
            return PlayerAvailabilityPolicy.Map(e, out bool available, out string reason) && Set(callsign, available, reason);
        }

        /// <summary>Landing and take-off from the player's ground contact. The first sample is the baseline; a change must hold
        /// for <see cref="GroundedHoldSeconds"/> so a bounce on touchdown does not flap the event.</summary>
        internal void ObserveGrounded(string callsign, bool valid, bool grounded, double now)
        {
            if (!valid) { _haveGround = false; _pendingSince = double.NaN; return; }
            if (!_haveGround) { _haveGround = true; _grounded = grounded; _pendingSince = double.NaN; return; }
            if (grounded == _grounded) { _pendingSince = double.NaN; return; }
            if (double.IsNaN(_pendingSince) || _pendingGrounded != grounded) { _pendingGrounded = grounded; _pendingSince = now; return; }
            if (now - _pendingSince < GroundedHoldSeconds) return;
            _grounded = grounded; _pendingSince = double.NaN;
            Observe(callsign, grounded ? AvailabilityEvent.Landed : AvailabilityEvent.Takeoff, null);
        }

        /// <summary>New mission or aircraft: available again, no ground baseline.</summary>
        internal void Reset() { _available = true; _haveGround = false; _pendingSince = double.NaN; }
        /// <summary>Resets only the ground baseline (a new aircraft); the availability stays.</summary>
        internal void ResetGround() { _haveGround = false; _pendingSince = double.NaN; }
    }
}
