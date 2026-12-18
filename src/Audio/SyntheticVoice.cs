using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BepInEx.Logging;
using Overwatch.Api;
using Overwatch.Speech;
using SpeechLib;

namespace Overwatch.Audio
{
    /// <summary>Windows built-in voices (SAPI through the game's Interop.SpeechLib) for sentences that have no
    /// recording. Synthesis runs on the speech worker thread; the finished samples go through the same radio effects,
    /// reception and queue as recorded lines. Unavailable or disabled means caption-only, exactly as before.</summary>
    internal static class SyntheticVoice
    {
        internal const string Prefix = "__synth__:";
        private static readonly object Gate = new object();
        private static Config _config;
        private static ManualLogSource _log;
        private static List<string> _installed;
        private static bool _probed, _unavailableLogged;

        internal static void Configure(Config config, ManualLogSource log) { _config = config; _log = log; }
        internal static bool Is(string voice) => voice != null && voice.StartsWith(Prefix, StringComparison.Ordinal);
        internal static string NameOf(string voice) => Is(voice) ? voice.Substring(Prefix.Length) : null;

        /// <summary>Voice id for a speaker, stable per callsign, or null when synthesis is off or unavailable.</summary>
        internal static string VoiceFor(string callsign)
        {
            if (_config == null || !_config.SynthesisEnabled.Value) return null;
            var voices = Usable();
            string name = ApiMap.PickVoice(callsign, voices);
            return name == null ? null : Prefix + name;
        }

        private static List<string> Usable()
        {
            lock (Gate)
            {
                if (!_probed) { _probed = true; _installed = Probe(); }
                if (_installed == null || _installed.Count == 0) return null;
                var wanted = ParseList(_config.SynthesisVoices.Value);
                if (wanted.Count == 0) return _installed;
                var chosen = new List<string>();
                foreach (string voice in _installed)
                    foreach (string want in wanted)
                        if (voice.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) { chosen.Add(voice); break; }
                return chosen.Count > 0 ? chosen : _installed;
            }
        }

        internal static List<string> ParseList(string csv)
        {
            var list = new List<string>();
            foreach (string part in (csv ?? "").Split(','))
            { string t = part.Trim(); if (t.Length > 0) list.Add(t); }
            return list;
        }

        private static List<string> Probe()
        {
            try
            {
                var names = new List<string>();
                RunSta(() =>
                {
                    var voice = new SpVoice();
                    var tokens = voice.GetVoices("", "");
                    for (int i = 0; i < tokens.Count; i++) names.Add(tokens.Item(i).GetDescription(0));
                });
                names.Sort(StringComparer.Ordinal);
                if (names.Count == 0) { LogUnavailable("no Windows voices are installed"); return null; }
                _log?.LogInfo("Synthetic voice: " + names.Count + " Windows voice(s) available.");
                return names;
            }
            catch (Exception error) { LogUnavailable(error.GetType().Name + ": " + error.Message); return null; }
        }

        private static void LogUnavailable(string why)
        {
            if (_unavailableLogged) return;
            _unavailableLogged = true;
            _log?.LogInfo("Synthetic voice unavailable (" + why + "); lines without a recording stay caption-only.");
        }

        /// <summary>Worker-thread entry: synthesise one line to samples. Throws on failure, which the pipeline turns into a caption.</summary>
        internal static ClipData Render(string voiceId, string text)
        {
            string name = NameOf(voiceId);
            int rate = _config == null ? 0 : _config.SynthesisRate.Value;
            string path = Path.Combine(Path.GetTempPath(), "overwatch-synth-" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                string spoken = (text ?? "").Replace('<', ' ').Replace('>', ' ');
                RunSta(() =>
                {
                    var voice = new SpVoice();
                    var tokens = voice.GetVoices("", "");
                    for (int i = 0; i < tokens.Count; i++)
                        if (tokens.Item(i).GetDescription(0) == name) { voice.Voice = tokens.Item(i); break; }
                    voice.Rate = rate;
                    var file = new SpFileStream();
                    ((ISpeechBaseStream)file).Format.Type = SpeechAudioFormatType.SAFT22kHz16BitMono;
                    file.Open(path, SpeechStreamFileMode.SSFMCreateForWrite, false);
                    voice.AudioOutputStream = file;
                    voice.Speak(spoken, SpeechVoiceSpeakFlags.SVSFDefault | SpeechVoiceSpeakFlags.SVSFIsNotXML);
                    file.Close();
                });
                var clip = WaveCodec.Decode(File.ReadAllBytes(path));
                clip.NativeRadioColor = false; // full radio filter, like any other non-radio source
                return clip;
            }
            finally { try { File.Delete(path); } catch { } }
        }

        private static void RunSta(Action work)
        {
            Exception failure = null;
            var thread = new Thread(() => { try { work(); } catch (Exception e) { failure = e; } }) { IsBackground = true, Name = "Overwatch synthetic voice" };
            try { thread.SetApartmentState(ApartmentState.STA); } catch { }
            thread.Start();
            if (!thread.Join(20000)) throw new TimeoutException("Speech synthesis did not finish.");
            if (failure != null) throw failure;
        }
    }
}
