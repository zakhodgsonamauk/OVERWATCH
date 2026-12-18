using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using Overwatch.Game;

namespace Overwatch.Api
{
    internal struct SpeakRequest
    {
        internal readonly OverwatchStation Station; internal readonly OverwatchNet Net;
        internal readonly string Text, Speaker; internal readonly OverwatchPriority Priority;
        internal readonly Action<bool> OnDone;
        internal SpeakRequest(OverwatchStation station, OverwatchNet net, string text, OverwatchPriority priority, string speaker, Action<bool> onDone = null)
        { Station = station; Net = net; Text = text; Priority = priority; Speaker = speaker; OnDone = onDone; }
    }

    internal struct MissionRequest
    {
        internal int Id; internal OverwatchMissionRole Role; internal GPos Centre; internal float Radius, TimeoutSeconds;
        internal uint Preferred; internal string Issuer, Reason; internal bool Remove;
    }

    internal static class AreaMissionDefaults
    {
        internal const float TimeoutSeconds = 1200f, RecheckSeconds = 10f, MinRadius = 100f, MaxRadius = 100000f;
    }

    /// <summary>Where a Speak request ends up: the director in the game, a recording fake in tests.</summary>
    internal interface ISpeakSink
    {
        bool Speak(OverwatchStation station, OverwatchNet net, string text, int directorPriority, bool urgent,
            float displaySeconds, string speaker);
    }

    /// <summary>Pure mappings and policies of the plug-in point; no game types, unit-testable.</summary>
    internal static class ApiMap
    {
        // Director priorities: chatter is 10, voice replies 60. Routine stays at chatter level so it is subject to
        // reduced-congestion rules like other chatter; Urgent outranks every reply and clears lower queued lines.
        internal static int DirectorPriority(OverwatchPriority p)
        {
            switch (p) { case OverwatchPriority.Routine: return 10; case OverwatchPriority.High: return 75; case OverwatchPriority.Urgent: return 96; default: return 50; }
        }
        internal static bool IsUrgent(OverwatchPriority p) { return p == OverwatchPriority.Urgent; }
        /// <summary>Playback rank 0..4 used by the audio pipeline for a director priority.</summary>
        internal static int SpeechRank(int directorPriority)
        { return directorPriority >= 90 ? 4 : directorPriority >= 70 ? 3 : directorPriority >= 50 ? 2 : directorPriority >= 20 ? 1 : 0; }
        internal static float DisplaySeconds(string text)
        {
            int words = 0; bool inWord = false;
            foreach (char c in text ?? "") { if (char.IsWhiteSpace(c)) inWord = false; else if (!inWord) { inWord = true; words++; } }
            return Math.Max(4f, Math.Min(14f, 1.5f + 0.4f * words));
        }
        internal static uint Fnv1a32(string s)
        {
            uint h = 2166136261u;
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(s ?? "")) { h ^= b; h *= 16777619u; }
            return h;
        }
        /// <summary>Stable voice for a callsign: voices[Fnv1a32(CALLSIGN) % count]; null when no voices.</summary>
        internal static string PickVoice(string callsign, IList<string> voices)
        {
            if (voices == null || voices.Count == 0) return null;
            return voices[(int)(Fnv1a32((callsign ?? "").ToUpperInvariant()) % (uint)voices.Count)];
        }
        /// <summary>The callsign to report, or null when it is empty.</summary>
        internal static string Callsign(string value) { return string.IsNullOrWhiteSpace(value) ? null : value.Trim(); }
        internal static List<string> ParseList(string csv)
        {
            var list = new List<string>();
            foreach (string part in (csv ?? "").Split(','))
            { string t = part.Trim(); if (t.Length > 0) list.Add(t); }
            return list;
        }
        internal static bool ValidMission(float radius, GPos centre)
        {
            return radius >= AreaMissionDefaults.MinRadius && radius <= AreaMissionDefaults.MaxRadius &&
                !float.IsNaN(centre.x + centre.y + centre.z) && !float.IsInfinity(centre.x + centre.y + centre.z);
        }
        /// <summary>The net and station a transcript run through <see cref="OverwatchApi.Interpret"/> is handled on.
        /// A named station wins over the net; HQ and air-to-air carry no commands, so those handle as Command.</summary>
        internal static Overwatch.Comms.RadioNet InterpretNet(OverwatchNet net, OverwatchStation station)
        {
            if (station == OverwatchStation.Tower) return Overwatch.Comms.RadioNet.Tower;
            if (station == OverwatchStation.Ground) return Overwatch.Comms.RadioNet.Tactical;
            if (net == OverwatchNet.Tower) return Overwatch.Comms.RadioNet.Tower;
            if (net == OverwatchNet.Tactical) return Overwatch.Comms.RadioNet.Tactical;
            return Overwatch.Comms.RadioNet.Command;
        }
        /// <summary>Calls subscribers in subscription order; the first that returns true wins and stops the chain.
        /// A subscriber that throws is skipped. Null list returns false at no cost.</summary>
        internal static bool Dispatch(TranscriptHandler handlers, OverwatchTranscript t, Action<Exception> onError = null)
        {
            if (handlers == null) return false;
            foreach (TranscriptHandler h in handlers.GetInvocationList())
            {
                try { if (h(t)) return true; }
                catch (Exception e) { if (onError != null) onError(e); }
            }
            return false;
        }
    }

    /// <summary>Shared state between the public API (any thread) and the director (main thread).</summary>
    internal static class ApiHub
    {
        internal static TranscriptHandler Heard, Unmatched;
        internal static Action<int, uint, string> TargetAssigned;
        internal static Action<int> Completed;
        internal static Action<int, string> Cancelled;
        internal static volatile bool Available;
        static volatile bool _external; static bool _externalSet;
        static readonly ConcurrentQueue<SpeakRequest> Speech = new ConcurrentQueue<SpeakRequest>();
        static readonly ConcurrentQueue<MissionRequest> Missions = new ConcurrentQueue<MissionRequest>();
        static int _nextMission;
        internal const int MaxQueued = 64;
        internal static Action<Exception> OnError;
        /// <summary>Completion of API lines (onDone); main thread only.</summary>
        internal static readonly SpeakCompletion Completion = new SpeakCompletion();
        internal static Action<string, bool, string> AvailabilityChanged;
        /// <summary>Set by the director once a mission runs; null (so PlayerCallsign is null) before that.</summary>
        internal static volatile Func<string> CallsignSource;

        internal static bool ExternalAuthority { get { return _external; } }
        internal static void SetExternalAuthority(bool on) { _external = on; _externalSet = true; }
        /// <summary>Config default applies only until a caller sets the switch.</summary>
        internal static void ApplyConfigDefault(bool on) { if (!_externalSet) _external = on; }

        internal static void RaiseAvailability(string callsign, bool available, string reason)
        { try { AvailabilityChanged?.Invoke(callsign, available, reason); } catch (Exception e) { OnError?.Invoke(e); } }
        internal static bool EnqueueSpeak(SpeakRequest r)
        {
            if (!Available || string.IsNullOrWhiteSpace(r.Text) || Speech.Count >= MaxQueued) return false;
            Speech.Enqueue(r); return true;
        }
        internal static int AddMission(OverwatchMissionRole role, GPos centre, float radius, uint preferred, string issuer, string reason, float timeout)
        {
            if (!Available || !ApiMap.ValidMission(radius, centre) || Missions.Count >= MaxQueued) return 0;
            int id = System.Threading.Interlocked.Increment(ref _nextMission);
            Missions.Enqueue(new MissionRequest { Id = id, Role = role, Centre = centre, Radius = radius, Preferred = preferred,
                Issuer = issuer ?? "", Reason = reason ?? "", TimeoutSeconds = timeout > 0 ? timeout : AreaMissionDefaults.TimeoutSeconds });
            return id;
        }
        internal static bool RemoveMission(int id)
        {
            if (!Available || id <= 0 || id > _nextMission) return false;
            Missions.Enqueue(new MissionRequest { Id = id, Remove = true }); return true;
        }
        internal static int DrainSpeech(ISpeakSink sink)
        {
            int accepted = 0;
            while (Speech.TryDequeue(out var r))
            {
                int p = ApiMap.DirectorPriority(r.Priority);
                // Register first: the sink may start the line at once. A refusal means it will never play.
                Completion.Register(r.Text, r.OnDone);
                if (sink.Speak(r.Station, r.Net, r.Text, p, ApiMap.IsUrgent(r.Priority), ApiMap.DisplaySeconds(r.Text), r.Speaker)) accepted++;
                else if (r.OnDone != null) Completion.Dropped(r.Text);
            }
            return accepted;
        }
        internal static bool TryDequeueMission(out MissionRequest r) { return Missions.TryDequeue(out r); }
        // Plug-in requests that must run on the main thread, with what the director supplies once it is running.
        internal static volatile Func<Snapshot> PictureSource;
        internal static volatile ITuningTarget Tuning;
        static readonly ConcurrentQueue<OverwatchTranscript> Interprets = new ConcurrentQueue<OverwatchTranscript>();
        /// <summary>True while a transcript from Interpret runs: TranscriptHeard is not raised for it (Unmatched still is).</summary>
        internal static bool Interpreting;
        static bool _pictureFailed;
        internal static bool EnqueueInterpret(OverwatchTranscript t)
        {
            if (!Available || t == null || string.IsNullOrWhiteSpace(t.Text) || Interprets.Count >= MaxQueued) return false;
            Interprets.Enqueue(t); return true;
        }
        internal static bool TryDequeueInterpret(out OverwatchTranscript t) { return Interprets.TryDequeue(out t); }
        /// <summary>Runs one queued Interpret transcript through the director's handler with the Heard check off.</summary>
        internal static void RunInterpret(OverwatchTranscript t, Action<OverwatchTranscript> handle)
        {
            Interpreting = true;
            try { handle(t); }
            catch (Exception e) { OnError?.Invoke(e); }
            finally { Interpreting = false; }
        }
        internal static OverwatchPicture GetPicture(int maxContacts)
        {
            try
            {
                if (!Available) return null;
                var source = PictureSource; if (source == null) return null;
                return PictureBuilder.Build(source(), maxContacts, ApiMap.Callsign(CallsignSource?.Invoke()));
            }
            catch (Exception e)
            {
                if (!_pictureFailed) { _pictureFailed = true; OnError?.Invoke(e); }
                return null;
            }
        }
        internal static bool Hear(OverwatchTranscript t) { return !Interpreting && ApiMap.Dispatch(Heard, t, OnError); }
        internal static bool Unmatch(OverwatchTranscript t) { return ApiMap.Dispatch(Unmatched, t, OnError); }
        internal static void Reset() // tests and mission end
        {
            while (Speech.TryDequeue(out _)) { } while (Missions.TryDequeue(out _)) { } while (Interprets.TryDequeue(out _)) { }
            Interpreting = false; _pictureFailed = false;
            Completion.DropAll(); AvailabilityChanged = null;
            Heard = null; Unmatched = null; TargetAssigned = null; Completed = null; Cancelled = null;
        }
        internal static void Safe<T>(Action<T> a, T v) { try { if (a != null) a(v); } catch (Exception e) { OnError?.Invoke(e); } }
        internal static void RaiseTarget(int m, uint t, string b) { try { TargetAssigned?.Invoke(m, t, b); } catch (Exception e) { OnError?.Invoke(e); } }
        internal static void RaiseCompleted(int m) { Safe(Completed, m); }
        internal static void RaiseCancelled(int m, string why) { try { Cancelled?.Invoke(m, why); } catch (Exception e) { OnError?.Invoke(e); } }
    }
}
