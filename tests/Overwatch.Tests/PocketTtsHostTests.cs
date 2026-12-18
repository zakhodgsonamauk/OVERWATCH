using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using Overwatch.Audio;
using Xunit;

namespace Overwatch.Tests
{
    public class PocketTtsHostTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "pthost-" + Guid.NewGuid().ToString("N"));
        private readonly List<PocketTtsHost> _hosts = new List<PocketTtsHost>();
        private readonly List<string> _log = new List<string>();
        // Unique process name per test class so other classes cannot race on it.
        private const string FakeName = "fake-pt-host-tests";

        public PocketTtsHostTests() { Directory.CreateDirectory(_dir); }

        public void Dispose()
        {
            foreach (var h in _hosts) h.Dispose();
            foreach (var p in Process.GetProcessesByName(FakeName)) { try { p.Kill(); } catch { } }
            try { Directory.Delete(_dir, true); } catch { }
            Environment.SetEnvironmentVariable("FAKE_READY_DELAY_MS", null);
            Environment.SetEnvironmentVariable("FAKE_NEVER_READY", null);
            Environment.SetEnvironmentVariable("FAKE_EXIT3_ONCE_FILE", null);
            Environment.SetEnvironmentVariable("FAKE_PID_FILE", null);
            Environment.SetEnvironmentVariable("FAKE_STDERR_LINES", null);
        }

        private string FakeDir()
        {
            string src = AppDomain.CurrentDomain.BaseDirectory;
            File.Copy(Path.Combine(src, "fake-pockettts-helper.exe"), Path.Combine(_dir, FakeName + ".exe"), true);
            return _dir;
        }

        private PocketTtsHost Make(string dir, int timeoutMs = 10000)
        {
            var h = new PocketTtsHost(dir, 2, Process.GetCurrentProcess().Id, FakeName + ".exe", timeoutMs);
            h.Log += m => { lock (_log) _log.Add(m); };
            _hosts.Add(h);
            return h;
        }

        private static bool Wait(Func<bool> cond, int ms)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(50); }
            return cond();
        }

        private static int CountFake() => Process.GetProcessesByName(FakeName).Length;

        [Fact]
        public void MissingExeLogsOnceAndStaysNull()
        {
            var h = Make(_dir);
            h.StartInBackground();
            Assert.True(Wait(() => _log.Count >= 1, 3000));
            Thread.Sleep(300);
            Assert.Null(h.BaseUri); Assert.Null(h.Voices);
            Assert.Single(_log);
            h.ReportUnreachable(); h.Dispose(); h.Dispose();
        }

        [Fact]
        public void SlowReadyReturnsAtOnceAndBaseUriAppearsLater()
        {
            Environment.SetEnvironmentVariable("FAKE_READY_DELAY_MS", "1500");
            var h = Make(FakeDir());
            var sw = Stopwatch.StartNew();
            h.StartInBackground(); h.StartInBackground();
            Assert.True(sw.ElapsedMilliseconds < 300, "StartInBackground blocked " + sw.ElapsedMilliseconds + " ms");
            Assert.Null(h.BaseUri);
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            Assert.Equal(new[] { "alba", "marius" }, h.Voices.ToArray());
            Assert.Equal(1, CountFake());
        }

        [Fact]
        public void NeverReadyGivesUpAtTheCutOffAndKillsIt()
        {
            Environment.SetEnvironmentVariable("FAKE_NEVER_READY", "1");
            var h = Make(FakeDir(), 1500);
            h.StartInBackground();
            Assert.True(Wait(() => _log.Any(l => l.Contains("not ready")), 6000));
            Assert.Null(h.BaseUri);
            Assert.True(Wait(() => CountFake() == 0, 3000));
        }

        [Fact]
        public void PortTakenRetriesWithAnotherPort()
        {
            Environment.SetEnvironmentVariable("FAKE_EXIT3_ONCE_FILE", Path.Combine(_dir, "once.flag"));
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            Assert.Contains(_log, l => l.Contains("port was taken"));
        }

        [Fact]
        public void KilledHelperRestartsOnceThenStaysDown()
        {
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            KillAllFakes();
            Assert.True(Wait(() => h.BaseUri == null, 3000));
            h.ReportUnreachable();
            Assert.True(Wait(() => h.BaseUri != null, 8000), "no restart");
            KillAllFakes();
            Assert.True(Wait(() => h.BaseUri == null, 3000));
            h.ReportUnreachable();
            Thread.Sleep(1500);
            Assert.Null(h.BaseUri);
            Assert.Contains(_log, l => l.Contains("staying down"));
            Assert.Equal(0, CountFake());
        }

        [Fact]
        public void HelperDyingBetweenLinesRestartsWithoutAReport()
        {
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            KillAllFakes();
            Assert.True(Wait(() => h.BaseUri != null && CountFake() == 1, 8000), "no restart after the helper exited on its own");
            Assert.Contains(_log, l => l.Contains("restarting once"));
            h.Dispose();
            Assert.True(Wait(() => CountFake() == 0, 3000));
        }

        [Fact]
        public void DisposeShutsHelperDownAndIsRepeatable()
        {
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            h.Dispose();
            Assert.True(Wait(() => CountFake() == 0, 3000));
            Assert.Null(h.BaseUri);
            h.Dispose();
            Make(_dir).Dispose(); // before start
        }

        [Fact]
        public void DuplicateReportAfterRestartKeepsTheFreshHelper()
        {
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            var first = h.BaseUri;
            KillAllFakes();
            h.ReportUnreachable(); h.ReportUnreachable(); h.ReportUnreachable(); // several in-flight lines
            Assert.True(Wait(() => h.BaseUri != null && h.BaseUri != first, 8000), "no restart");
            h.ReportUnreachable(); h.ReportUnreachable(); // late, stale
            Thread.Sleep(2000);
            Assert.NotNull(h.BaseUri);
            Assert.Equal(1, CountFake());
            Assert.DoesNotContain(_log, l => l.Contains("staying down"));
        }

        [Fact]
        public void ReportUnreachableReturnsAtOnce()
        {
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            KillAllFakes();
            var sw = Stopwatch.StartNew();
            h.ReportUnreachable();
            Assert.True(sw.ElapsedMilliseconds < 50, "blocked " + sw.ElapsedMilliseconds + " ms");
            Assert.True(Wait(() => h.BaseUri != null, 8000));
        }

        [Fact]
        public void ReportBeforeStartAndAfterDisposeDoNotThrow()
        {
            var h = Make(FakeDir());
            h.ReportUnreachable();
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            h.Dispose();
            h.ReportUnreachable();
            Thread.Sleep(300);
            Assert.Null(h.BaseUri);
            Assert.Equal(0, CountFake());
        }

        [Fact]
        public void DisposeBeforeReadyIsQuickAndLeavesNothing()
        {
            Environment.SetEnvironmentVariable("FAKE_NEVER_READY", "1");
            var h = Make(FakeDir(), 30000);
            h.StartInBackground();
            Assert.True(Wait(() => CountFake() == 1, 5000));
            var sw = Stopwatch.StartNew();
            h.Dispose();
            Assert.True(sw.ElapsedMilliseconds <= 2000, "Dispose took " + sw.ElapsedMilliseconds + " ms");
            Assert.True(Wait(() => CountFake() == 0, 2000));
            Thread.Sleep(600);
            Assert.DoesNotContain(_log, l => l.Contains("exited before it was ready"));
        }

        [Fact]
        public void DisposeDuringLaunchIsQuickAndLeavesNothing()
        {
            Environment.SetEnvironmentVariable("FAKE_NEVER_READY", "1");
            var h = Make(FakeDir(), 30000);
            h.StartInBackground();
            var sw = Stopwatch.StartNew();
            h.Dispose();
            Assert.True(sw.ElapsedMilliseconds <= 2000, "Dispose took " + sw.ElapsedMilliseconds + " ms");
            Assert.True(Wait(() => CountFake() == 0, 2000));
            Thread.Sleep(800);
            Assert.Equal(0, CountFake());
        }

        [Fact]
        public void HelperStderrGoesToLogCappedAt200Lines()
        {
            Environment.SetEnvironmentVariable("FAKE_STDERR_LINES", "250");
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            Assert.True(Wait(() => { lock (_log) return _log.Any(l => l.Contains("suppressed")); }, 3000));
            lock (_log)
            {
                Assert.Equal(200, _log.Count(l => l.StartsWith("[pockettts] fake log line")));
                Assert.Equal(1, _log.Count(l => l.Contains("further helper output suppressed")));
            }
        }

        [Fact]
        public void VoicesIsReadOnly()
        {
            var h = Make(FakeDir());
            h.StartInBackground();
            Assert.True(Wait(() => h.BaseUri != null, 8000));
            Assert.False(h.Voices is List<string>);
        }

        private static void KillAllFakes()
        {
            foreach (var p in Process.GetProcessesByName(FakeName)) { try { p.Kill(); p.WaitForExit(1000); } catch { } }
        }
    }
}
