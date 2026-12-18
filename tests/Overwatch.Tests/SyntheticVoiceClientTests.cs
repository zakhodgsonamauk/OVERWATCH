using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Overwatch.Audio;
using Xunit;

namespace Overwatch.Tests
{
    internal sealed class FakeHost : IPocketTtsHost
    {
        public Uri BaseUri { get; set; }
        public IReadOnlyList<string> Voices { get; set; }
        public int Unreachable, Disposed, Started;
        public void StartInBackground() { Started++; }
        public void ReportUnreachable() { Unreachable++; }
        public void Dispose() { Disposed++; }
        public event Action<string> Log;
        public void Say(string s) => Log?.Invoke(s);
    }

    /// <summary>In-process fake helper on 127.0.0.1.</summary>
    internal sealed class FakeHelper : IDisposable
    {
        private readonly HttpListener _l = new HttpListener();
        internal readonly Uri Base;
        internal Func<string, (int status, byte[] body)> Handler = _ => (200, TinyWav());
        internal readonly List<string> Bodies = new List<string>();
        internal int Delay;
        internal FakeHelper()
        {
            int port = FreePort();
            Base = new Uri("http://127.0.0.1:" + port + "/");
            _l.Prefixes.Add(Base.ToString());
            _l.Start();
            new Thread(Loop) { IsBackground = true }.Start();
        }
        private void Loop()
        {
            while (_l.IsListening)
            {
                HttpListenerContext c;
                try { c = _l.GetContext(); } catch { return; }
                try
                {
                    string body = new StreamReader(c.Request.InputStream, Encoding.UTF8).ReadToEnd();
                    lock (Bodies) Bodies.Add(body);
                    if (Delay > 0) Thread.Sleep(Delay);
                    var r = Handler(body);
                    if (r.status == -1) { c.Response.Abort(); continue; } // reset before any reply
                    if (r.status == -2) // reset in the middle of the body
                    {
                        c.Response.StatusCode = 200; c.Response.ContentLength64 = 1000;
                        c.Response.OutputStream.Write(new byte[10], 0, 10); c.Response.OutputStream.Flush();
                        c.Response.Abort(); continue;
                    }
                    c.Response.StatusCode = r.status;
                    c.Response.ContentType = r.status == 200 ? "audio/wav" : "application/json";
                    c.Response.OutputStream.Write(r.body, 0, r.body.Length);
                    c.Response.Close();
                }
                catch { }
            }
        }
        internal static int FreePort()
        {
            var t = new TcpListener(IPAddress.Loopback, 0); t.Start();
            int p = ((IPEndPoint)t.LocalEndpoint).Port; t.Stop(); return p;
        }
        internal static byte[] TinyWav()
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + 8); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(24000); w.Write(48000); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(8); for (int i = 0; i < 4; i++) w.Write((short)(i * 100));
            return ms.ToArray();
        }
        public void Dispose() { try { _l.Stop(); _l.Close(); } catch { } }
    }

    public class SyntheticVoiceClientTests
    {
        static PocketTtsClient Make(FakeHost host, List<string> log = null, string filter = "", int rate = 2)
            => new PocketTtsClient(host, () => filter, () => rate, (log ?? new List<string>()).Add);

        [Fact]
        public void Caption_only_before_the_helper_is_ready()
        {
            var host = new FakeHost { Voices = null };
            Assert.Null(Make(host).VoiceFor("Marshal"));
        }

        [Fact]
        public void Voice_pick_uses_the_helper_list_and_is_stable()
        {
            var host = new FakeHost { Voices = new[] { "alba", "marius", "javert" } };
            var c = Make(host);
            string a = c.VoiceFor("Marshal");
            Assert.Contains(a, host.Voices);
            Assert.Equal(a, c.VoiceFor("MARSHAL"));
        }

        [Fact]
        public void Voice_filter_narrows_case_insensitively_and_falls_back_when_nothing_matches()
        {
            var host = new FakeHost { Voices = new[] { "alba", "marius", "javert" } };
            Assert.Equal("marius", Make(host, filter: "MAR").VoiceFor("Anyone"));
            Assert.Equal("javert", Make(host, filter: "nothing, jav").VoiceFor("Anyone"));
            Assert.Contains(Make(host, filter: "zzz").VoiceFor("Anyone"), host.Voices);
        }

        [Theory]
        [InlineData(0, 1f)] [InlineData(2, 1.1f)] [InlineData(-10, 0.5f)] [InlineData(10, 1.5f)] [InlineData(99, 1.5f)]
        public void Speed_is_one_plus_rate_over_twenty(int rate, float speed) => Assert.Equal(speed, PocketTtsClient.SpeedFor(rate), 4);

        [Fact]
        public void A_good_render_returns_the_wav_and_posts_voice_text_speed()
        {
            using (var h = new FakeHelper())
            {
                var host = new FakeHost { BaseUri = h.Base, Voices = new[] { "alba" } };
                var wav = Make(host, rate: 2).Speak("alba", "Falcon \"one\" one");
                Assert.Equal(FakeHelper.TinyWav(), wav);
                Assert.Equal("{\"voice\":\"alba\",\"text\":\"Falcon \\\"one\\\" one\",\"speed\":1.1}", h.Bodies[0]);
            }
        }

        [Fact]
        public void Not_ready_host_throws_without_counting()
        {
            var host = new FakeHost { BaseUri = null };
            var log = new List<string>();
            var c = Make(host, log);
            for (int i = 0; i < 5; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
            Assert.False(c.Off);
        }

        [Fact]
        public void Three_500s_in_a_row_switch_synthesis_off_with_one_off_line_and_a_first_failure_reason()
        {
            using (var h = new FakeHelper())
            {
                h.Handler = _ => (500, Encoding.UTF8.GetBytes("{\"error\":\"boom\"}"));
                var host = new FakeHost { BaseUri = h.Base, Voices = new[] { "alba" } };
                var log = new List<string>();
                var c = Make(host, log);
                for (int i = 0; i < 3; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.True(c.Off);
                Assert.Null(c.VoiceFor("Marshal"));
                Assert.Equal(2, log.Count);
                Assert.Contains("boom", log[0]);
                Assert.Contains("switched off", log[1]);
                Assert.Equal(0, host.Unreachable);
            }
        }

        [Fact]
        public void A_success_resets_the_failure_count()
        {
            using (var h = new FakeHelper())
            {
                bool fail = true;
                h.Handler = _ => fail ? (500, Encoding.UTF8.GetBytes("{}")) : (200, FakeHelper.TinyWav());
                var host = new FakeHost { BaseUri = h.Base, Voices = new[] { "alba" } };
                var c = Make(host);
                for (int i = 0; i < 2; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                fail = false; c.Speak("alba", "x");
                fail = true;
                for (int i = 0; i < 2; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.False(c.Off);
                Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.True(c.Off);
            }
        }

        [Fact]
        public void A_timeout_counts_as_a_failure()
        {
            using (var h = new FakeHelper())
            {
                h.Delay = 1500;
                var host = new FakeHost { BaseUri = h.Base, Voices = new[] { "alba" } };
                var c = Make(host); c.TimeoutMs = 300;
                Assert.Throws<TimeoutException>(() => c.Speak("alba", "x"));
                Assert.Equal(0, host.Unreachable);
                for (int i = 0; i < 2; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.True(c.Off);
            }
        }

        [Fact]
        public void Connection_refused_reports_unreachable_and_counts()
        {
            var host = new FakeHost { BaseUri = new Uri("http://127.0.0.1:" + FakeHelper.FreePort() + "/"), Voices = new[] { "alba" } };
            var c = Make(host);
            for (int i = 0; i < 3; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
            Assert.Equal(3, host.Unreachable);
            Assert.True(c.Off);
        }

        [Theory]
        [InlineData(-1)] [InlineData(-2)]
        public void A_reset_counts_and_reports_unreachable(int mode)
        {
            using (var h = new FakeHelper())
            {
                h.Handler = _ => (mode, new byte[0]);
                var host = new FakeHost { BaseUri = h.Base, Voices = new[] { "alba" } };
                var c = Make(host);
                for (int i = 0; i < 3; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.Equal(3, host.Unreachable);
                Assert.True(c.Off);
            }
        }

        [Fact]
        public void Once_off_a_line_throws_without_counting_again()
        {
            using (var h = new FakeHelper())
            {
                h.Handler = _ => (500, Encoding.UTF8.GetBytes("{}"));
                var host = new FakeHost { BaseUri = h.Base };
                var log = new List<string>();
                var c = Make(host, log);
                for (int i = 0; i < 6; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.Equal(2, log.Count);
                Assert.Equal(3, h.Bodies.Count); // no request after the gate closed
            }
        }

        [Fact]
        public void A_null_voice_name_does_not_crash_the_request()
        {
            using (var h = new FakeHelper())
            {
                var host = new FakeHost { BaseUri = h.Base };
                Make(host).Speak(null, "x");
                Assert.Contains("\"voice\":\"\"", h.Bodies[0]);
            }
        }

        public sealed class HostWithCtor : IPocketTtsHost
        {
            public string Dir; public int Threads, Pid;
            HostWithCtor(string d, int t, int p) { Dir = d; Threads = t; Pid = p; } // non-public on purpose
            public Uri BaseUri => null; public IReadOnlyList<string> Voices => null;
            public void StartInBackground() { } public void ReportUnreachable() { } public void Dispose() { }
            public event Action<string> Log { add { } remove { } }
        }
        public sealed class HostWithoutCtor : IPocketTtsHost
        {
            public Uri BaseUri => null; public IReadOnlyList<string> Voices => null;
            public void StartInBackground() { } public void ReportUnreachable() { } public void Dispose() { }
            public event Action<string> Log { add { } remove { } }
        }

        [Fact]
        public void A_type_with_the_string_int_int_constructor_is_created()
        {
            var h = (HostWithCtor)PocketTtsClient.CreateHost(typeof(HostWithCtor), "dir", 2, 77);
            Assert.Equal("dir", h.Dir); Assert.Equal(2, h.Threads); Assert.Equal(77, h.Pid);
        }

        [Fact]
        public void A_missing_type_or_constructor_gives_one_log_line_and_no_host()
        {
            foreach (var type in new[] { (Type)null, typeof(HostWithoutCtor) })
            {
                var log = new List<string>();
                Assert.Null(PocketTtsClient.StartHost(true, false, () => PocketTtsClient.CreateHost(type, "d", 2, 1), log.Add));
                Assert.Single(log);
            }
        }

        [Fact]
        public void A_503_is_not_counted()
        {
            using (var h = new FakeHelper())
            {
                h.Handler = _ => (503, Encoding.UTF8.GetBytes("{}"));
                var host = new FakeHost { BaseUri = h.Base };
                var c = Make(host);
                for (int i = 0; i < 4; i++) Assert.ThrowsAny<Exception>(() => c.Speak("alba", "x"));
                Assert.False(c.Off); Assert.Equal(0, host.Unreachable);
            }
        }

        [Fact]
        public void A_400_is_reported_but_not_counted()
        {
            using (var h = new FakeHelper())
            {
                h.Handler = _ => (400, Encoding.UTF8.GetBytes("{\"error\":\"unknown voice\"}"));
                var host = new FakeHost { BaseUri = h.Base };
                var c = Make(host);
                for (int i = 0; i < 4; i++) Assert.ThrowsAny<Exception>(() => c.Speak("nope", "x"));
                Assert.False(c.Off);
            }
        }

        [Fact]
        public void Enabled_false_creates_no_host()
        {
            int made = 0;
            Assert.Null(PocketTtsClient.StartHost(false, false, () => { made++; return new FakeHost(); }, null));
            Assert.Equal(0, made);
        }

        [Fact]
        public void A_multiplayer_client_creates_no_host()
        {
            int made = 0;
            Assert.Null(PocketTtsClient.StartHost(true, true, () => { made++; return new FakeHost(); }, null));
            Assert.Equal(0, made);
        }

        [Fact]
        public void Host_starts_once_and_its_log_lines_are_forwarded()
        {
            var host = new FakeHost(); var log = new List<string>();
            var got = PocketTtsClient.StartHost(true, false, () => host, log.Add);
            Assert.Same(host, got); Assert.Equal(1, host.Started);
            host.Say("hello");
            Assert.Equal(new[] { "hello" }, log);
        }

        [Fact]
        public void A_factory_that_throws_means_caption_only_and_one_log_line()
        {
            var log = new List<string>();
            Assert.Null(PocketTtsClient.StartHost(true, false, () => throw new InvalidOperationException("missing"), log.Add));
            Assert.Single(log);
        }
    }
}
