using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Overwatch.Audio
{
    /// <summary>Starts the PocketTTS helper program, waits for it to be ready, restarts it once if it dies, and makes
    /// sure it never outlives the game (Windows Job Object). Every public member is safe to call from any thread and
    /// never throws; trouble goes to <see cref="Log"/>.</summary>
    internal sealed class PocketTtsHost : IPocketTtsHost
    {
        private const int MaxStderrLines = 200;
        internal const string ExeName = "pockettts-helper.exe";
        private readonly string _helperDir, _exeName;
        private readonly int _threads, _parentPid, _readyTimeoutMs;
        private readonly object _gate = new object();
        private NativeJob _job;
        private Process _process;
        private Uri _baseUri;
        private IReadOnlyList<string> _voices;
        private bool _reportPending, _handling;
        private int _stderrLines;
        private bool _started, _disposed, _launching, _down;
        private int _restarts;
        private int _generation;

        public event Action<string> Log;

        public PocketTtsHost(string helperDir, int threads, int parentPid)
            : this(helperDir, threads, parentPid, ExeName, 30000) { }

        internal PocketTtsHost(string helperDir, int threads, int parentPid, string exeName, int readyTimeoutMs)
        {
            _helperDir = helperDir; _threads = threads < 1 ? 2 : threads; _parentPid = parentPid;
            _exeName = exeName; _readyTimeoutMs = readyTimeoutMs;
        }

        public Uri BaseUri
        {
            get { lock (_gate) { return _baseUri != null && Alive(_process) ? _baseUri : null; } }
        }

        public IReadOnlyList<string> Voices
        {
            get { lock (_gate) { return _baseUri != null && Alive(_process) ? _voices : null; } }
        }

        public void StartInBackground()
        {
            try
            {
                lock (_gate)
                {
                    if (_started || _disposed) return;
                    _started = true;
                    _launching = true;
                }
                StartThread("PocketTTS host", () => { Launch(CurrentGeneration()); });
            }
            catch (Exception e) { lock (_gate) _launching = false; Say("PocketTTS start failed: " + e.Message); }
        }

        /// <summary>Only flags the report and returns at once; the health probe, kill and restart run on a host thread.</summary>
        public void ReportUnreachable()
        {
            try
            {
                lock (_gate)
                {
                    if (_disposed || _down || !_started || _launching) return; // stale reports during a (re)launch are ignored
                    _reportPending = true;
                    if (_handling) return;
                    _handling = true;
                }
                StartThread("PocketTTS report", HandleReports);
            }
            catch (Exception e) { lock (_gate) _handling = false; Say("PocketTTS report failed: " + e.Message); }
        }

        private void HandleReports()
        {
            while (true)
            {
                Uri uri;
                lock (_gate)
                {
                    if (!_reportPending || _disposed || _down || _launching) { _reportPending = false; _handling = false; return; }
                    _reportPending = false;
                    uri = _baseUri;
                }
                if (uri == null) continue; // helper never became ready: not a crash, nothing to restart
                List<string> ignored;
                if (CheckHealth(uri, out ignored, 500)) continue; // still answering: the report was stale
                bool restart;
                int generation;
                lock (_gate)
                {
                    if (_disposed || _down) continue;
                    if (_restarts >= 1) { _down = true; restart = false; }
                    else { _restarts = 1; restart = true; _launching = true; }
                    _baseUri = null; _voices = null;
                    generation = _generation;
                }
                KillCurrent();
                if (!restart) { Say("PocketTTS helper unreachable again; staying down for this session."); continue; }
                Say("PocketTTS helper unreachable; restarting once.");
                try { Launch(generation); }
                catch (Exception e) { Say("PocketTTS helper failed: " + e.Message); }
                finally { lock (_gate) { _launching = false; _reportPending = false; } }
            }
        }

        public void Dispose()
        {
            Process process;
            Uri uri;
            NativeJob job;
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                _generation++;
                process = _process; uri = _baseUri; job = _job;
                _process = null; _baseUri = null; _voices = null; _job = null;
            }
            var total = Stopwatch.StartNew();
            try
            {
                if (process != null)
                {
                    // Never ready: no shutdown request, kill at once. Otherwise ask nicely, 2 s in total.
                    if (uri != null && Alive(process))
                    {
                        TryShutdown(uri);
                        int left = 2000 - (int)total.ElapsedMilliseconds;
                        try { if (left > 0 && !process.HasExited) process.WaitForExit(left); } catch { }
                    }
                    try { if (!process.HasExited) process.Kill(); } catch { }
                    try { process.Dispose(); } catch { }
                }
            }
            catch { }
            try { job?.Dispose(); } catch { }
        }

        private int CurrentGeneration() { lock (_gate) return _generation; }

        private void StartThread(string name, Action body)
        {
            new Thread(() =>
            {
                try { body(); }
                catch (Exception e) { Say(name + " failed: " + e.Message); }
                finally { if (name == "PocketTTS host") lock (_gate) _launching = false; }
            }) { IsBackground = true, Name = name }.Start();
        }

        private void Launch(int generation)
        {
            string exe = FindExe();
            if (exe == null)
            {
                Say("PocketTTS helper not found in " + _helperDir + "; lines stay caption-only.");
                return;
            }
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(_readyTimeoutMs);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                int port = FreePort();
                Process process = StartProcess(exe, port);
                if (process == null) return;
                lock (_gate)
                {
                    if (_disposed || generation != _generation) { Kill(process); return; }
                    _process = process;
                }
                int result = WaitReady(process, port, deadline, generation);
                if (result == 1 || result == 0) { if (result == 0) Kill(process); return; } // ready, or cancelled by Dispose
                if (result == 3 && attempt == 0) { Say("PocketTTS port was taken; retrying with another port."); continue; }
                if (result == 2) Say("PocketTTS helper not ready within " + (_readyTimeoutMs / 1000) + " s; lines stay caption-only.");
                else if (result == 3) Say("PocketTTS helper exited: port taken twice.");
                else Say("PocketTTS helper exited before it was ready.");
                Kill(process);
                lock (_gate) { if (_process == process) _process = null; }
                return;
            }
        }

        // 0 = cancelled, 1 = ready, 2 = timeout, 3 = exit code 3 (port taken), 4 = other exit
        private int WaitReady(Process process, int port, DateTime deadline, int generation)
        {
            var uri = new Uri("http://127.0.0.1:" + port + "/");
            while (true)
            {
                lock (_gate) { if (_disposed || generation != _generation) return 0; }
                if (!Alive(process))
                {
                    lock (_gate) { if (_disposed || generation != _generation) return 0; }
                    int code = -1;
                    try { code = process.ExitCode; } catch { }
                    return code == 3 ? 3 : 4;
                }
                List<string> voices;
                if (CheckHealth(uri, out voices, 1000))
                {
                    lock (_gate)
                    {
                        if (_disposed || generation != _generation) return 0;
                        _voices = voices.AsReadOnly(); _baseUri = uri;
                    }
                    Say("PocketTTS helper ready on port " + port + " (" + voices.Count + " voices).");
                    return 1;
                }
                if (DateTime.UtcNow >= deadline) return 2;
                Thread.Sleep(250);
            }
        }

        private string FindExe()
        {
            try
            {
                string direct = Path.Combine(_helperDir ?? "", _exeName);
                if (File.Exists(direct)) return direct;
                string nested = Path.Combine(_helperDir ?? "", "pockettts", _exeName);
                return File.Exists(nested) ? nested : null;
            }
            catch { return null; }
        }

        private Process StartProcess(string exe, int port)
        {
            try
            {
                var info = new ProcessStartInfo(exe,
                    "--port " + port + " --parent-pid " + _parentPid + " --threads " + _threads)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetDirectoryName(exe)
                };
                Process process = Process.Start(info);
                if (process == null) { Say("PocketTTS helper did not start."); return null; }
                process.ErrorDataReceived += OnStderr;
                try { process.BeginErrorReadLine(); } catch { }
                // A helper that dies between lines is noticed here too, not only when a line fails; the stale-report
                // guard in ReportUnreachable ignores this during a (re)launch, after Dispose, and for an old process.
                try { process.Exited += (s, e) => ReportUnreachable(); process.EnableRaisingEvents = true; } catch { }
                AssignToJob(process);
                return process;
            }
            catch (Exception e) { Say("PocketTTS helper did not start: " + e.Message); return null; }
        }

        private void OnStderr(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data)) return;
            int n = Interlocked.Increment(ref _stderrLines);
            if (n <= MaxStderrLines) Say("[pockettts] " + e.Data);
            else if (n == MaxStderrLines + 1) Say("[pockettts] further helper output suppressed.");
        }

        private void AssignToJob(Process process)
        {
            NativeJob job;
            lock (_gate)
            {
                if (_job == null && !_disposed) _job = NativeJob.TryCreate();
                job = _job;
            }
            if (job == null || !job.Assign(process.Handle))
                Say("PocketTTS helper is not in a Job Object; it relies on its own parent-pid check.");
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
            finally { listener.Stop(); }
        }

        private static bool CheckHealth(Uri baseUri, out List<string> voices, int timeoutMs)
        {
            voices = null;
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(new Uri(baseUri, "health"));
                request.Timeout = timeoutMs; request.ReadWriteTimeout = timeoutMs; request.Proxy = null;
                using (var response = (HttpWebResponse)request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    string body = reader.ReadToEnd();
                    if (response.StatusCode != HttpStatusCode.OK) return false;
                    if (!Regex.IsMatch(body, "\"ready\"\\s*:\\s*true")) return false;
                    voices = new List<string>();
                    Match array = Regex.Match(body, "\"voices\"\\s*:\\s*\\[(.*?)\\]", RegexOptions.Singleline);
                    if (array.Success)
                        foreach (Match m in Regex.Matches(array.Groups[1].Value, "\"([^\"]*)\""))
                            voices.Add(m.Groups[1].Value);
                    return true;
                }
            }
            catch { return false; }
        }

        private static void TryShutdown(Uri baseUri)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create(new Uri(baseUri, "shutdown"));
                request.Method = "POST"; request.Timeout = 500; request.ReadWriteTimeout = 500; request.ContentLength = 0; request.Proxy = null;
                using (request.GetResponse()) { }
            }
            catch { }
        }

        private void KillCurrent()
        {
            Process process;
            lock (_gate) { process = _process; _process = null; }
            Kill(process);
        }

        private static void Kill(Process process)
        {
            if (process == null) return;
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(1000); } } catch { }
            try { process.Dispose(); } catch { }
        }

        private static bool Alive(Process process)
        {
            try { return process != null && !process.HasExited; } catch { return false; }
        }

        private void Say(string message)
        {
            try { if (!_disposed) Log?.Invoke(message); } catch { }
        }
    }
}
