using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Overwatch.Api;
using Xunit;

namespace Overwatch.Tests
{
    public class SynthGateTests
    {
        static bool WaitFor(Func<bool> done) { var sw = Stopwatch.StartNew(); while (!done() && sw.ElapsedMilliseconds < 5000) Thread.Sleep(5); return done(); }

        [Fact]
        public void A_probe_that_never_returns_never_blocks_and_means_caption_only()
        {
            var release = new ManualResetEvent(false);
            var gate = new SynthGate(() => { release.WaitOne(); return new List<string> { "A" }; }, null);
            var sw = Stopwatch.StartNew();
            gate.Start();
            Assert.Null(gate.Voices);                         // what Speak sees: no voice, so caption only
            Assert.Null(ApiMap.PickVoice("Sabre", gate.Voices));
            Assert.False(gate.Ready);
            Assert.True(sw.ElapsedMilliseconds < 1000);       // Start and the lookups returned at once
            release.Set();                                    // let the background thread end
            Assert.True(WaitFor(() => gate.Ready));
            Assert.Equal(new List<string> { "A" }, gate.Voices);
        }

        [Fact]
        public void Probe_failure_or_zero_voices_means_unavailable_and_logs_once()
        {
            var log = new List<string>();
            var failing = new SynthGate(() => throw new InvalidOperationException("no COM"), log.Add);
            failing.Start(); Assert.True(WaitFor(() => failing.Ready));
            Assert.Null(failing.Voices); Assert.Single(log); Assert.Contains("no COM", log[0]);
            var empty = new SynthGate(() => new List<string>(), null);
            empty.Start(); Assert.True(WaitFor(() => empty.Ready));
            Assert.Null(empty.Voices);
        }

        [Fact]
        public void Start_runs_the_probe_only_once()
        {
            int calls = 0;
            var gate = new SynthGate(() => { Interlocked.Increment(ref calls); return new List<string> { "A" }; }, null);
            gate.Start(); gate.Start(); gate.Start();
            Assert.True(WaitFor(() => gate.Ready));
            Assert.Equal(1, calls);
        }

        static SynthGate Ready(List<string> log)
        {
            var gate = new SynthGate(() => new List<string> { "A", "B" }, log.Add);
            gate.Start(); Assert.True(WaitFor(() => gate.Ready)); return gate;
        }

        [Fact]
        public void First_failure_is_logged_with_its_reason_and_later_ones_are_not_repeated()
        {
            var log = new List<string>(); var gate = Ready(log);
            gate.RenderFailed("COMException: boom");
            gate.RenderSucceeded();
            gate.RenderFailed("COMException: boom again");
            var line = Assert.Single(log);
            Assert.Contains("boom", line); Assert.DoesNotContain("again", line);
            Assert.NotNull(gate.Voices); Assert.False(gate.Off);
        }

        [Fact]
        public void Three_failures_in_a_row_switch_synthesis_off_and_log_it_once()
        {
            var log = new List<string>(); var gate = Ready(log);
            gate.RenderFailed("x"); gate.RenderFailed("x");
            Assert.False(gate.Off);
            gate.RenderFailed("x");
            Assert.True(gate.Off); Assert.Null(gate.Voices);
            gate.RenderFailed("x"); gate.RenderFailed("x");
            Assert.Equal(2, log.Count);                        // first failure + "switched off", never again
            Assert.Contains("switched off", log[1]);
        }

        [Fact]
        public void A_success_resets_the_run_of_failures()
        {
            var gate = Ready(new List<string>());
            gate.RenderFailed("x"); gate.RenderFailed("x"); gate.RenderSucceeded(); gate.RenderFailed("x"); gate.RenderFailed("x");
            Assert.False(gate.Off); Assert.NotNull(gate.Voices);
        }
    }
}
