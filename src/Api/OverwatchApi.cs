using System;
using Overwatch.Game;

namespace Overwatch.Api
{
    /// <summary>Station that speaks a line sent through <see cref="OverwatchApi.Speak"/>.</summary>
    public enum OverwatchStation { Awacs, Tower, Command, Ground }

    /// <summary>Radio net a line is transmitted on. Only listeners on that net hear it, under the normal reception model.</summary>
    public enum OverwatchNet { Command, Tactical, Air, Tower }

    /// <summary>Queue priority of a spoken line. Urgent goes ahead of everything else queued on its net.</summary>
    public enum OverwatchPriority { Routine, Normal, High, Urgent }

    /// <summary>Kind of area mission; decides which detected tracks may be assigned.</summary>
    public enum OverwatchMissionRole { Cas, Strike, Sead, Cap, MaritimeStrike }

    /// <summary>One player transmission after speech recognition.</summary>
    public sealed class OverwatchTranscript
    {
        /// <summary>Recognised words, as heard.</summary>
        public string Text;
        /// <summary>Net the player transmitted on.</summary>
        public OverwatchNet Net;
        /// <summary>Station the call is meant for (Command when no station was named).</summary>
        public OverwatchStation Station;
        /// <summary>Station or callsign parsed from the opening words, or "" when none was named.</summary>
        public string AddressedTo = "";
        /// <summary>Mission time in seconds when the transcript was ready.</summary>
        public float Time;
    }

    /// <summary>Returns true when the transcript has been handled; later subscribers and OVERWATCH then skip it.</summary>
    public delegate bool TranscriptHandler(OverwatchTranscript transcript);

    /// <summary>
    /// Small public plug-in point: make OVERWATCH speak, hear every player transcript, and put area missions on
    /// the TASK board. Everything is passive until a plug-in uses it. Members are safe to call from any thread;
    /// events are raised on the game's main thread.
    /// </summary>
    public static class OverwatchApi
    {
        /// <summary>Fires for each player transmission BEFORE OVERWATCH interprets it. First handler to return true wins.</summary>
        public static event TranscriptHandler TranscriptHeard
        { add { ApiHub.Heard += value; } remove { ApiHub.Heard -= value; } }

        /// <summary>Fires when OVERWATCH would answer "unable" or "say again", BEFORE that line is queued. Return true to claim it.</summary>
        public static event TranscriptHandler TranscriptUnmatched
        { add { ApiHub.Unmatched += value; } remove { ApiHub.Unmatched -= value; } }

        /// <summary>A target inside a mission's area was assigned. Arguments: mission id, target (track) id, spoken brief.</summary>
        public static event Action<int, uint, string> MissionTargetAssigned
        { add { ApiHub.TargetAssigned += value; } remove { ApiHub.TargetAssigned -= value; } }

        /// <summary>All targets found for the mission have been destroyed. Raised once per mission.</summary>
        public static event Action<int> MissionCompleted
        { add { ApiHub.Completed += value; } remove { ApiHub.Completed -= value; } }

        /// <summary>The mission ended without completing. Arguments: mission id, reason ("removed", "timeout", ...).</summary>
        public static event Action<int, string> MissionCancelled
        { add { ApiHub.Cancelled += value; } remove { ApiHub.Cancelled -= value; } }

        /// <summary>True once OVERWATCH is running in a mission and accepts requests.</summary>
        public static bool IsAvailable => ApiHub.Available;

        /// <summary>
        /// While true OVERWATCH makes no missions of its own. The caller owns tasking. The configuration entry
        /// Tasking.ExternalAuthority is only the start-up default.
        /// </summary>
        public static bool ExternalAuthority => ApiHub.ExternalAuthority;

        public static void SetExternalAuthority(bool on) { ApiHub.SetExternalAuthority(on); }

        /// <summary>
        /// Queues a spoken line through OVERWATCH's own queue, priority rules, captions and radio effects.
        /// Returns false when the text is empty or OVERWATCH is not available; true means it was accepted for queuing
        /// (it can still be dropped later by duplicate or congestion rules, as any radio line can).
        /// <paramref name="speakerCallsign"/> picks a stable voice per speaker; null uses the station name.
        /// </summary>
        public static bool Speak(OverwatchStation station, OverwatchNet net, string text, OverwatchPriority priority,
            string speakerCallsign = null)
        {
            return ApiHub.EnqueueSpeak(new SpeakRequest(station, net, text, priority, speakerCallsign));
        }

        /// <summary>
        /// Puts an area mission on the TASK board. AWACS assigns individual detected tracks of the right kind inside the
        /// circle, preferred target first, re-assigns as they die and says "task complete" when none are left.
        /// Returns the mission id, or 0 when the request is invalid.
        /// </summary>
        public static int AddAreaMission(OverwatchMissionRole role, GPos centre, float radiusMeters,
            uint preferredTargetId, string issuerCallsign, string reason, float timeoutSeconds = 1200f)
        {
            return ApiHub.AddMission(role, centre, radiusMeters, preferredTargetId, issuerCallsign, reason, timeoutSeconds);
        }

        /// <summary>Cancels a mission (raises MissionCancelled with reason "removed"). False if it is unknown or finished.</summary>
        public static bool RemoveMission(int missionId) { return ApiHub.RemoveMission(missionId); }
    }
}
