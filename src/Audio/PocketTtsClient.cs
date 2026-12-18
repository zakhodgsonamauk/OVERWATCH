using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Overwatch.Api;

namespace Overwatch.Audio
{
    /// <summary>Talks to the PocketTTS helper (through IPocketTtsHost) for lines that have no recording. Pure logic with
    /// no Unity or BepInEx types, so it is unit-tested with a fake host and a fake listener. VoiceFor never blocks;
    /// Speak runs on the speech worker thread and returns WAV bytes or throws.</summary>
    internal sealed class PocketTtsClient
    {
        internal const int DefaultTimeoutMs = 15000;
        internal int TimeoutMs = DefaultTimeoutMs; // settable so tests need not wait 15 s
        private readonly IPocketTtsHost _host;
        private readonly Func<string> _voiceFilter;
        private readonly Func<int> _rate;
        private readonly SynthGate _gate;

        internal PocketTtsClient(IPocketTtsHost host, Func<string> voiceFilter, Func<int> rate, Action<string> log)
        {
            _host = host; _voiceFilter = voiceFilter; _rate = rate;
            _gate = new SynthGate(() => null, log); // only the failure cut-off is used; voices come from the host
        }

        /// <summary>Creates and starts the host when synthesis is enabled and this is not a multiplayer client; otherwise null.</summary>
        internal static IPocketTtsHost StartHost(bool enabled, bool multiplayerClient, Func<IPocketTtsHost> factory, Action<string> log)
        {
            if (!enabled || multiplayerClient || factory == null) return null;
            IPocketTtsHost host = null;
            try
            {
                host = factory();
                if (host == null) return null;
                host.Log += line => log?.Invoke(line);
                host.StartInBackground();
                return host;
            }
            catch (Exception e)
            {
                log?.Invoke("Synthetic voice unavailable (" + e.GetType().Name + ": " + e.Message + "); lines without a recording stay caption-only.");
                try { host?.Dispose(); } catch { }
                return null;
            }
        }

        internal bool Off => _gate.Off;

        /// <summary>Voice name for a speaker, or null (caption only) while the helper's voice list is unknown or synthesis is off.</summary>
        internal string VoiceFor(string callsign)
        {
            if (_gate.Off) return null;
            var all = _host.Voices;
            if (all == null || all.Count == 0) return null;
            return ApiMap.PickVoice(callsign, Usable(all));
        }

        private List<string> Usable(IReadOnlyList<string> all)
        {
            var wanted = ApiMap.ParseList(_voiceFilter());
            var chosen = new List<string>();
            if (wanted.Count > 0)
                foreach (string voice in all)
                    foreach (string want in wanted)
                        if (voice.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0) { chosen.Add(voice); break; }
            return chosen.Count > 0 ? chosen : new List<string>(all);
        }

        internal static float SpeedFor(int rate) => 1f + Math.Max(-10, Math.Min(10, rate)) / 20f;

        /// <summary>Worker thread: one POST /speak. Returns the WAV bytes. Throws on failure after counting it.</summary>
        internal byte[] Speak(string voice, string text)
        {
            if (_gate.Off) throw new InvalidOperationException("Synthesis is off.");
            try
            {
                var wav = Post(voice, text);
                _gate.RenderSucceeded();
                return wav;
            }
            catch (Exception e)
            {
                if (!(e is NotCountedException)) _gate.RenderFailed(e.GetType().Name + ": " + e.Message);
                throw;
            }
        }

        private sealed class NotCountedException : Exception { internal NotCountedException(string m) : base(m) { } }

        private byte[] Post(string voice, string text)
        {
            var baseUri = _host.BaseUri;
            if (baseUri == null) throw new NotCountedException("The voice helper is not ready.");
            string json = "{\"voice\":" + Quote(voice ?? "") + ",\"text\":" + Quote(text ?? "") + ",\"speed\":" + SpeedFor(_rate()).ToString("0.###", CultureInfo.InvariantCulture) + "}";
            byte[] body = Encoding.UTF8.GetBytes(json);
            var request = (HttpWebRequest)WebRequest.Create(new Uri(baseUri, "speak"));
            request.Method = "POST"; request.ContentType = "application/json"; request.ContentLength = body.Length;
            request.Timeout = TimeoutMs; request.ReadWriteTimeout = TimeoutMs; request.Proxy = null; request.KeepAlive = false;
            request.ServicePoint.Expect100Continue = false; // the helper need not answer 100-continue
            try
            {
                using (var s = request.GetRequestStream()) s.Write(body, 0, body.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var stream = response.GetResponseStream())
                {
                    var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    return ms.ToArray();
                }
            }
            catch (WebException e)
            {
                switch (e.Status)
                {
                    case WebExceptionStatus.Timeout:
                        throw new TimeoutException("The voice helper took longer than " + TimeoutMs / 1000 + " s.");
                    case WebExceptionStatus.ConnectFailure:
                    case WebExceptionStatus.ConnectionClosed:
                    case WebExceptionStatus.ReceiveFailure:
                    case WebExceptionStatus.SendFailure:
                    case WebExceptionStatus.KeepAliveFailure:
                        try { _host.ReportUnreachable(); } catch { }
                        throw new IOException("The voice helper is not answering (" + e.Status + ").");
                    case WebExceptionStatus.ProtocolError:
                        using (e.Response)
                        {
                            int code = (int)((HttpWebResponse)e.Response).StatusCode;
                            if (code == 500) throw new InvalidOperationException("The voice helper failed to synthesise (HTTP 500): " + ReadBody(e.Response));
                            throw new NotCountedException("The voice helper refused the request (HTTP " + code + "): " + ReadBody(e.Response));
                        }
                    default:
                        throw;
                }
            }
            catch (IOException e)
            {
                // A stall or reset while reading the body surfaces as an IOException around a SocketException.
                var socket = e.InnerException as SocketException;
                if (socket != null && socket.SocketErrorCode == SocketError.TimedOut)
                    throw new TimeoutException("The voice helper stopped sending (timeout).");
                if (socket != null)
                {
                    try { _host.ReportUnreachable(); } catch { }
                    throw new IOException("The voice helper is not answering (connection reset).");
                }
                throw;
            }
        }

        /// <summary>Builds a host through its (string, int, int) constructor, public or not. A missing type or constructor throws,
        /// which <see cref="StartHost"/> turns into one log line and caption-only.</summary>
        internal static IPocketTtsHost CreateHost(Type type, string dir, int threads, int pid)
        {
            if (type == null) throw new InvalidOperationException("PocketTtsHost is not part of this build");
            var ctor = type.GetConstructor(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(int), typeof(int) }, null);
            if (ctor == null) throw new InvalidOperationException(type.Name + " has no (string, int, int) constructor");
            return (IPocketTtsHost)ctor.Invoke(new object[] { dir, threads, pid });
        }

        private static string ReadBody(WebResponse r)
        {
            try { using (var rd = new StreamReader(r.GetResponseStream(), Encoding.UTF8)) { string s = rd.ReadToEnd(); return s.Length > 200 ? s.Substring(0, 200) : s; } }
            catch { return ""; }
        }

        private static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"') sb.Append("\\\""); else if (c == '\\') sb.Append("\\\\");
                else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
    }
}
