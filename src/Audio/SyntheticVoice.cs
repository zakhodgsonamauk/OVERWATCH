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
    /// recording. Voices are found on a background thread at start-up; until that finishes, or when it fails, lines stay
    /// caption-only. Synthesis runs on the speech worker thread; the finished samples go through the same radio effects,
    /// reception and queue as recorded lines. The main thread never waits on COM.</summary>
    internal static class SyntheticVoice
    {
        internal const string Prefix = "__synth__:";
        private static Config _config;
        private static ManualLogSource _log;
        private static SynthGate _gate;

        internal static void Configure(Config config, ManualLogSource log)
        {
            _config = config; _log = log;
            if (_gate != null || config == null || !config.SynthesisEnabled.Value) return;
            _gate = new SynthGate(Probe, message => _log?.LogInfo(message));
            _gate.Start();
        }
        internal static bool Is(string voice) => voice != null && voice.StartsWith(Prefix, StringComparison.Ordinal);
        internal static string NameOf(string voice) => Is(voice) ? voice.Substring(Prefix.Length) : null;

        /// <summary>Voice id for a speaker, stable per callsign, or null (caption only) when synthesis is off, still starting,
        /// unavailable or switched off after repeated failures. Never blocks.</summary>
        internal static string VoiceFor(string callsign)
        {
            var gate = _gate;
            if (_config == null || gate == null || !_config.SynthesisEnabled.Value) return null;
            var installed = gate.Voices;
            if (installed == null) return null;
            string name = ApiMap.PickVoice(callsign, Usable(installed));
            return name == null ? null : Prefix + name;
        }

        private static List<string> Usable(List<string> installed)
        {
            var wanted = ApiMap.ParseList(_config.SynthesisVoices.Value);
            if (wanted.Count == 0) return installed;
            var chosen = new List<string>();
            foreach (string voice in installed)
                foreach (string want in wanted)
                    if (voice.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) { chosen.Add(voice); break; }
            return chosen.Count > 0 ? chosen : installed;
        }

        // Runs on the probe's own background thread.
        private static List<string> Probe()
        {
            var names = new List<string>();
            RunSta(() =>
            {
                var voice = new SpVoice();
                var tokens = voice.GetVoices("", "");
                for (int i = 0; i < tokens.Count; i++) names.Add(tokens.Item(i).GetDescription(0));
            });
            names.Sort(StringComparer.Ordinal);
            if (names.Count == 0)
            {
                _log?.LogInfo("Synthetic voice unavailable (no Windows voices are installed); lines without a recording stay caption-only.");
                return null;
            }
            _log?.LogInfo("Synthetic voice: " + names.Count + " Windows voice(s) available.");
            return names;
        }

        /// <summary>Worker-thread entry: synthesise one line to samples. Throws on failure, which the pipeline turns into a caption.</summary>
        internal static ClipData Render(string voiceId, string text)
        {
            var gate = _gate;
            try
            {
                if (gate == null || gate.Off) throw new InvalidOperationException("Synthesis is off.");
                var clip = RenderCore(NameOf(voiceId), text);
                gate.RenderSucceeded();
                return clip;
            }
            catch (Exception error)
            {
                gate?.RenderFailed(error.GetType().Name + ": " + error.Message);
                throw;
            }
        }

        private static ClipData RenderCore(string name, string text)
        {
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

        // Only ever called from background threads (probe, speech worker), never the main thread.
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
