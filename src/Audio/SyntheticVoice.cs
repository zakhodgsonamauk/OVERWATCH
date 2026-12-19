using System;
using System.IO;
using BepInEx.Logging;
using Overwatch.Comms;
using Overwatch.Speech;

namespace Overwatch.Audio
{
    /// <summary>Speaks lines that have no recording with PocketTTS, which runs in a separate helper program (never inside the
    /// game process). Until the helper is ready, or when it is missing or down, lines stay caption-only. Synthesis runs on the
    /// speech worker thread; the finished samples go through the same radio effects, reception and queue as recorded lines.
    /// The main thread never waits on the helper.</summary>
    internal static class SyntheticVoice
    {
        internal const string Prefix = "__synth__:";
        private static Config _config;
        private static ManualLogSource _log;
        private static volatile IPocketTtsHost _host;
        private static volatile PocketTtsClient _client;
        // One factory line: 919's PocketTtsHost drops in here.
        // Looked up by name so this file builds before the host class exists; then a missing class is a logged caption-only start.
        internal static Func<string, int, int, IPocketTtsHost> HostFactory = (dir, threads, pid) =>
        {
            return PocketTtsClient.CreateHost(typeof(SyntheticVoice).Assembly.GetType("Overwatch.Audio.PocketTtsHost"), dir, threads, pid);
        };

        internal static void Configure(Config config, ManualLogSource log)
        {
            _config = config; _log = log;
            if (_host != null || config == null) return;
            bool client = MultiplayerRadio.Active && !MultiplayerRadio.Host;
            string dir = HelperDir(config);
            _host = PocketTtsClient.StartHost(config.SynthesisEnabled.Value, client,
                () => HostFactory(dir, 2, System.Diagnostics.Process.GetCurrentProcess().Id), line => _log?.LogInfo(line));
            if (_host == null) return;
            _client = new PocketTtsClient(_host, () => _config.SynthesisVoices.Value, () => _config.SynthesisRate.Value, line => _log?.LogInfo(line));
            _quitHandler = () => { try { _host?.Dispose(); } catch { } };
            UnityEngine.Application.quitting += _quitHandler;
        }

        private static Action _quitHandler;

        /// <summary>Hot reload / plugin stop: stops the PocketTTS helper program and forgets this copy's host and client.</summary>
        internal static void Shutdown()
        {
            if (_quitHandler != null) { UnityEngine.Application.quitting -= _quitHandler; _quitHandler = null; }
            var host = _host; _host = null; _client = null; _config = null;
            try { host?.Dispose(); } catch { }
        }

        private static string HelperDir(Config config)
        {
            string set = config.SynthesisHelperPath.Value;
            if (!string.IsNullOrWhiteSpace(set)) return set;
            return Path.Combine(ContentPaths.PluginRoot ?? ".", "pockettts");
        }

        internal static bool Is(string voice) => voice != null && voice.StartsWith(Prefix, StringComparison.Ordinal);
        internal static string NameOf(string voice) => Is(voice) ? voice.Substring(Prefix.Length) : null;

        /// <summary>Voice id for a speaker, stable per callsign, or null (caption only) when synthesis is off, the helper is
        /// not ready, or it was switched off after repeated failures. Never blocks.</summary>
        internal static string VoiceFor(string callsign)
        {
            var client = _client;
            if (_config == null || client == null || !_config.SynthesisEnabled.Value) return null;
            string name = client.VoiceFor(callsign);
            return name == null ? null : Prefix + name;
        }

        /// <summary>Worker-thread entry: synthesise one line to samples. Throws on failure, which the pipeline turns into a caption.</summary>
        internal static ClipData Render(string voiceId, string text)
        {
            var client = _client;
            if (client == null) throw new InvalidOperationException("Synthesis is off.");
            var clip = WaveCodec.Decode(client.Speak(NameOf(voiceId), text));
            clip.NativeRadioColor = false; // full radio filter, like any other non-radio source
            return clip;
        }
    }
}
