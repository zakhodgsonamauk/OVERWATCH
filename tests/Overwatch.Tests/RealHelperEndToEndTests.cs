using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Overwatch.Audio;
using Xunit;

namespace Overwatch.Tests
{
    /// <summary>The real PocketTTS helper driven through the same host and client code the game uses.
    /// Runs only when POCKETTTS_DIR names a folder made by tools/fetch-pockettts.ps1; otherwise it passes without doing anything.
    /// Set POCKETTTS_WAV_OUT to also write the synthesised WAVs there.</summary>
    public class RealHelperEndToEndTests
    {
        [Fact]
        public void RealHelperSpeaksThroughHostAndClient()
        {
            string dir = Environment.GetEnvironmentVariable("POCKETTTS_DIR");
            if (string.IsNullOrEmpty(dir) || !File.Exists(Path.Combine(dir, "pockettts-helper.exe"))) return;
            string outDir = Environment.GetEnvironmentVariable("POCKETTTS_WAV_OUT");
            var log = new List<string>();
            using (var host = new PocketTtsHost(dir, 2, Process.GetCurrentProcess().Id))
            {
                host.Log += line => { lock (log) log.Add(line); };
                var start = Stopwatch.StartNew();
                host.StartInBackground();
                Assert.True(start.ElapsedMilliseconds < 300, "StartInBackground blocked");
                var ready = Stopwatch.StartNew();
                while (host.BaseUri == null && ready.ElapsedMilliseconds < 30000) Thread.Sleep(50);
                Assert.True(host.BaseUri != null, "helper not ready: " + string.Join(" | ", log));
                Assert.Equal(19, host.Voices.Count);
                Assert.DoesNotContain("jean", host.Voices);
                Assert.DoesNotContain("cosette", host.Voices);

                var client = new PocketTtsClient(host, () => "", () => 2, line => { lock (log) log.Add(line); });
                string[] callsigns = { "MARSHAL", "IRON TIDE", "BASTION" };
                foreach (string callsign in callsigns)
                {
                    string voice = client.VoiceFor(callsign);
                    Assert.False(string.IsNullOrEmpty(voice));
                    var timer = Stopwatch.StartNew();
                    byte[] wav = client.Speak(voice, "Viper flight, " + callsign + ". Push to grid Kilo five, SEAD first, strike follows in six minutes.");
                    long ms = timer.ElapsedMilliseconds;
                    Assert.True(wav.Length > 44 && wav[0] == 'R' && wav[1] == 'I' && wav[2] == 'F' && wav[3] == 'F');
                    Assert.Equal(1, BitConverter.ToInt16(wav, 22));  // mono
                    Assert.Equal(16, BitConverter.ToInt16(wav, 34)); // 16-bit
                    int rate = BitConverter.ToInt32(wav, 24);
                    double seconds = (wav.Length - 44) / 2.0 / rate;
                    Console.WriteLine("e2e " + callsign + " -> " + voice + ": " + ms + " ms for " + seconds.ToString("0.00") + " s of audio at " + rate + " Hz");
                    if (!string.IsNullOrEmpty(outDir)) File.WriteAllBytes(Path.Combine(outDir, callsign.Replace(' ', '_') + "-" + voice + ".wav"), wav);
                }
            }
            Thread.Sleep(500);
            Assert.Empty(Process.GetProcessesByName("pockettts-helper"));
        }
    }
}
