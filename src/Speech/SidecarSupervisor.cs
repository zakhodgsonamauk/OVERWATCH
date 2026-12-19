using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;

namespace Overwatch.Speech
{
    internal sealed class SidecarSupervisor
    {
        private readonly Config _config;
        private readonly ManualLogSource _log;
        private readonly object _exchange = new object();
        private Process _process;
        private bool _retiring;
        private volatile bool _disposed;
        private DateTime _nextPoll;
        private DateTime _nextLaunch;
        private DateTime _started;
        private const int StartupDeadlineSeconds = 120;
        private int _probing;
        private volatile RadioServiceReport _report = new RadioServiceReport(RadioServiceState.Starting, "");

        internal SidecarSupervisor(Config config, ManualLogSource log)
        {
            _config = config;
            _log = log;
        }

        internal RadioServiceState RecognitionState => _report.State;
        internal string RecognitionDevice => _report.Device;
        internal string FailureReason => _report.Detail;

        internal void Tick()
        {
            if (_disposed || DateTime.UtcNow < _nextPoll || Interlocked.Exchange(ref _probing, 1) != 0)
                return;
            _nextPoll = DateTime.UtcNow.AddSeconds(2);
            bool enabled = _config.Enabled.Value && _config.VoiceCommandsEnabled.Value && _config.AutoStartSidecar.Value;
            Task.Run(() => Probe(enabled));
        }

        private void Probe(bool enabled)
        {
            bool locked = Monitor.TryEnter(_exchange);
            try
            {
                if (!locked || _disposed) return;
                if (!enabled)
                {
                    Retire();
                    _report = new RadioServiceReport(RadioServiceState.Disabled, "Local recognition disabled");
                    return;
                }
                if (_process != null && _process.HasExited)
                {
                    _process.Dispose();
                    _process = null;
                    _retiring = false;
                }
                if (_process == null)
                {
                    if (DateTime.UtcNow < _nextLaunch) return;
                    _nextLaunch = DateTime.UtcNow.AddSeconds(10);
                    _process = Process.Start(CreateStartInfo());
                    if (_process == null) throw new IOException("Speech worker did not start");
                    _started = DateTime.UtcNow;
                    _report = new RadioServiceReport(RadioServiceState.Starting, "Starting recognition");
                    _log?.LogInfo("Started the bundled speech worker over private process streams.");
                    return;
                }
                if (_retiring) return;
                var next = ServiceHealthPolicy.Recognition(Exchange("{\"op\":\"health\"}", 4000), enabled);
                if (next.State != _report.State)
                    _log?.LogInfo("Speech recognition: " + ServiceHealthPolicy.Label(next.State));
                _report = next;
                if (next.State != RadioServiceState.Ready && DateTime.UtcNow - _started > TimeSpan.FromSeconds(StartupDeadlineSeconds))
                    throw new TimeoutException("Recognition startup exceeded its readiness deadline");
            }
            catch (Exception error)
            {
                Retire();
                _report = new RadioServiceReport(RadioServiceState.Offline, error.Message);
                _log?.LogWarning("Speech worker unavailable: " + error.Message);
            }
            finally
            {
                if (locked) Monitor.Exit(_exchange);
                Interlocked.Exchange(ref _probing, 0);
            }
        }

        internal string Transcribe(byte[] wav, string prompt)
        {
            if (wav.Length > 3 * 1024 * 1024) throw new InvalidDataException("Radio capture is too long");
            string request = "{\"op\":\"transcribe\",\"audio_b64\":\"" + Convert.ToBase64String(wav) +
                "\",\"prompt\":\"" + MiniJson.Escape(prompt) + "\"}";
            string response;
            lock (_exchange)
            {
                if (_disposed || _retiring || _process == null || _process.HasExited || RecognitionState != RadioServiceState.Ready)
                    throw new InvalidOperationException("Speech recognition is not ready");
                try
                {
                    response = Exchange(request, 18000);
                    if (MiniJson.ExtractString(response, "code") == "stt_timeout")
                        _report = new RadioServiceReport(RadioServiceState.Starting, "Restarting recognition");
                }
                catch
                {
                    _report = new RadioServiceReport(RadioServiceState.Offline, "Recognition worker did not respond");
                    Retire();
                    throw;
                }
            }
            string error = MiniJson.ExtractString(response, "error");
            if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(error);
            string transcript = MiniJson.ExtractString(response, "text");
            if (_config.LogVoiceTranscripts.Value && !string.IsNullOrEmpty(transcript))
                _log?.LogInfo("Speech diagnostic: " + MiniJson.Escape(transcript));
            return transcript;
        }

        private string Exchange(string request, int timeoutMs)
        {
            var worker = _process;
            Task<string> exchange = WriteAndRead(worker.StandardInput.BaseStream, worker.StandardOutput, request);
            if (!exchange.Wait(timeoutMs))
            {
                _ = exchange.ContinueWith(task => { _ = task.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                throw new TimeoutException("The speech worker did not respond in time");
            }
            string response = exchange.GetAwaiter().GetResult();
            if (response == null || response.Length > 65536) throw new IOException("Invalid speech worker response");
            return response;
        }

        private static async Task<string> WriteAndRead(Stream input, StreamReader output, string request)
        {
            byte[] message = Encoding.UTF8.GetBytes(request + "\n");
            await input.WriteAsync(message, 0, message.Length).ConfigureAwait(false);
            await input.FlushAsync().ConfigureAwait(false);
            return await output.ReadLineAsync().ConfigureAwait(false);
        }

        private void Retire()
        {
            if (_process == null || _retiring) return;
            _retiring = true;
            var worker = _process;
            // This exact Process was launched by this supervisor. EOF is graceful;
            // a deadline also covers hung native inference and model initialization.
            try { worker.StandardInput.BaseStream.Dispose(); }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is ObjectDisposedException) { }
            Task.Run(() =>
            {
                try { if (!worker.WaitForExit(1000)) { worker.Kill(); worker.WaitForExit(1000); } }
                catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is ObjectDisposedException) { }
            });
        }

        internal void Suspend()
        {
            Task.Run(() =>
            {
                lock (_exchange)
                {
                    Retire();
                    _report = new RadioServiceReport(RadioServiceState.Disabled, "Recognition suspended");
                }
            });
        }

        /// <summary>Hot reload: stops the speech worker and waits (bounded) until the process is gone, so the next copy can start its own.
        /// The worker talks over private pipes of this process, so a new copy cannot reconnect to it: stop and restart is the only option.</summary>
        internal void ShutdownAndWait(int waitMs)
        {
            _disposed = true;
            Process worker;
            bool locked = Monitor.TryEnter(_exchange, waitMs);
            try { worker = _process; _process = null; _retiring = true; }
            finally { if (locked) Monitor.Exit(_exchange); }
            if (worker == null) return;
            try { worker.StandardInput.BaseStream.Dispose(); }
            catch (Exception error) when (error is IOException || error is InvalidOperationException || error is ObjectDisposedException) { }
            try { if (!worker.WaitForExit(1500)) { worker.Kill(); worker.WaitForExit(1000); } }
            catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is ObjectDisposedException) { }
            finally { worker.Dispose(); }
        }

        internal void Shutdown()
        {
            _disposed = true;
            Task.Run(() =>
            {
                lock (_exchange)
                {
                    Retire();
                    var worker = _process;
                    _process = null;
                    if (worker != null) Task.Run(() =>
                    {
                        try { if (!worker.WaitForExit(1500)) { worker.Kill(); worker.WaitForExit(1000); } }
                        catch (Exception error) when (error is InvalidOperationException || error is System.ComponentModel.Win32Exception || error is ObjectDisposedException) { }
                        finally { worker.Dispose(); }
                    });
                }
            });
        }

        private static ProcessStartInfo CreateStartInfo()
        {
            string sidecar = ContentPaths.At("sidecar");
            string runtime = Path.Combine(sidecar, "runtime", "python.exe");
            string launcher = Path.Combine(ContentPaths.PluginRoot, "services", "launch.py");
            if (!File.Exists(runtime) || !File.Exists(launcher))
                throw new FileNotFoundException("The bundled recognition files are incomplete");
            var start = new ProcessStartInfo(runtime, "-u \"" + launcher + "\"")
            {
                WorkingDirectory = sidecar,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            start.EnvironmentVariables.Remove("PYTHONHOME");
            start.EnvironmentVariables.Remove("PYTHONPATH");
            start.EnvironmentVariables.Remove("OVERWATCH_LOCAL_RUNTIME_CONFIG");
            start.EnvironmentVariables["PYTHONNOUSERSITE"] = "1";
            start.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"] = "1";
            start.EnvironmentVariables["PYTHONUTF8"] = "1";
            start.EnvironmentVariables["OVERWATCH_STT_BACKEND"] = "cpu";
            start.EnvironmentVariables["OVERWATCH_RECOGNITION_DATA"] = sidecar;
            start.EnvironmentVariables.Remove("OVERWATCH_VERIFIED_NVIDIA_SPEECH");
            using (var game = Process.GetCurrentProcess())
                start.EnvironmentVariables["OVERWATCH_GAME_PID"] = game.Id.ToString();
            NvidiaSpeechAddon.Current?.ConfigureService(start);
            return start;
        }
    }
}
