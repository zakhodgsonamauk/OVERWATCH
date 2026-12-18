<#
 Protocol tests for pockettts-helper.exe (917 contract) against the REAL helper. Starts and stops its own processes only.
   tools\test-pockettts-helper.ps1 -HelperDir <dir with pockettts-helper.exe, model\, voices\> [-Port 53439] [-WavDir <dir>]
 Exit code = number of failed checks. Writes metrics at the end.
#>
param([Parameter(Mandatory)][string]$HelperDir, [int]$Port = 53439, [string]$WavDir)
$ErrorActionPreference = 'Stop'
$exe = Join-Path $HelperDir 'pockettts-helper.exe'
$base = "http://127.0.0.1:$Port"
$fail = 0; $started = @()
function Check($name, $ok, $detail = '') { if ($ok) { Write-Host "PASS $name $detail" } else { Write-Host "FAIL $name $detail"; $script:fail++ } }
function Start-Helper($port, $parentPid, $threads = 2, $hooks = $true, $delayMs = 0) {
  $psi = New-Object Diagnostics.ProcessStartInfo $exe
  $psi.Arguments = "--port $port --parent-pid $parentPid --threads $threads"
  $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; $psi.RedirectStandardError = $true
  if ($hooks) { $psi.EnvironmentVariables['PTH_TEST_HOOKS'] = '1' }
  if ($delayMs) { $psi.EnvironmentVariables['PTH_LOAD_DELAY_MS'] = "$delayMs" }
  $p = [Diagnostics.Process]::Start($psi); $script:started += $p
  $null = $p.StandardError.ReadToEndAsync()   # drain stderr so the pipe never blocks the helper
  return $p
}
function Http($method, $path, $body = $null, $port = $Port) {
  try {
    $r = Invoke-WebRequest -Uri "http://127.0.0.1:$port$path" -Method $method -Body $body -ContentType 'application/json' -UseBasicParsing -TimeoutSec 60 -SkipHttpErrorCheck
    return @{ Code = [int]$r.StatusCode; Body = $r.Content; Raw = $r.RawContentStream; Type = $r.Headers['Content-Type'] }
  } catch [System.Net.WebException] {
    $resp = $_.Exception.Response
    if ($resp) { $sr = New-Object IO.StreamReader($resp.GetResponseStream()); return @{ Code = [int]$resp.StatusCode; Body = $sr.ReadToEnd() } }
    return @{ Code = 0; Body = $_.Exception.Message }
  } catch { return @{ Code = 0; Body = $_.Exception.Message } }
}
function Wait-Ready($port, $sec = 30) {
  $t = [Diagnostics.Stopwatch]::StartNew()
  while ($t.Elapsed.TotalSeconds -lt $sec) { $h = Http GET '/health' $null $port; if ($h.Code -eq 200 -and ($h.Body | ConvertFrom-Json).ready) { return $t.Elapsed.TotalSeconds }; Start-Sleep -Milliseconds 100 }
  return -1
}
$line = 'Viper flight, Marshal. Push to grid Kilo five, SEAD first, strike follows in six minutes.'
$ten  = 'Viper flight, Marshal. Push to grid Kilo five now.'
try {
  # a stand-in parent we can kill
  $parent = Start-Process -PassThru -WindowStyle Hidden powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 600'
  $started += $parent

  # --- 503 while loading + health before ready (load delayed by a test hook)
  $h1 = Start-Helper $Port $parent.Id 2 $true 3000
  $deadline = (Get-Date).AddSeconds(10); do { $hb = Http GET '/health'; Start-Sleep -Milliseconds 50 } until ($hb.Code -eq 200 -or (Get-Date) -gt $deadline)
  Check 'health answers while loading' ($hb.Code -eq 200)
  Check 'health ready=false before ready' (-not ($hb.Body | ConvertFrom-Json).ready) $hb.Body
  $sp = Http POST '/speak' (@{voice='alba';text=$ten}|ConvertTo-Json)
  Check 'speak before ready -> 503' ($sp.Code -eq 503) "code=$($sp.Code)"
  $rt = Wait-Ready $Port
  Check 'becomes ready' ($rt -gt 0) ("after {0:N1}s more (incl. 3s test delay)" -f $rt)
  $hj = (Http GET '/health').Body | ConvertFrom-Json
  Check 'health ready=true, sample_rate 24000' ($hj.ready -and $hj.sample_rate -eq 24000) ($hj | ConvertTo-Json -Compress)
  Check 'voices sorted, non-empty, version set' ($hj.voices.Count -gt 0 -and (($hj.voices -join ',') -eq (($hj.voices | Sort-Object { $_ } -CaseSensitive) -join ',')) -and $hj.version) ("$($hj.voices.Count) voices")
  Check 'no NC / non-English voices exposed' (-not ($hj.voices | Where-Object { 'jean','cosette','giovanni','lola','juergen','rafael','estelle' -contains $_ }))

  # --- speak OK
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $sp = Http POST '/speak' (@{voice='alba';text=$ten;speed=1.0}|ConvertTo-Json)
  $secs10 = $sw.Elapsed.TotalSeconds
  $bytes = $sp.Raw.ToArray()
  $riff = [Text.Encoding]::ASCII.GetString($bytes,0,4); $fmt = [BitConverter]::ToUInt16($bytes,20); $ch=[BitConverter]::ToUInt16($bytes,22); $sr=[BitConverter]::ToUInt32($bytes,24); $bits=[BitConverter]::ToUInt16($bytes,34)
  Check 'speak 200 audio/wav' ($sp.Code -eq 200 -and $sp.Type -like 'audio/wav*') "type=$($sp.Type)"
  Check 'wav is mono 16-bit PCM 24000' ($riff -eq 'RIFF' -and $fmt -eq 1 -and $ch -eq 1 -and $sr -eq 24000 -and $bits -eq 16) "fmt=$fmt ch=$ch sr=$sr bits=$bits"
  $audioSec = ($bytes.Length - 44) / 2 / 24000.0
  Check 'speak with speed 1.5 accepted (ignored)' ((Http POST '/speak' (@{voice='alba';text=$ten;speed=1.5}|ConvertTo-Json)).Code -eq 200)

  # --- 400 cases
  Check 'unknown voice -> 400 json error' (($r=Http POST '/speak' (@{voice='nope';text='hi'}|ConvertTo-Json)).Code -eq 400 -and ($r.Body|ConvertFrom-Json).error) $r.Body
  Check 'NC voice cosette -> 400' ((Http POST '/speak' (@{voice='cosette';text='hi'}|ConvertTo-Json)).Code -eq 400)
  Check 'empty text -> 400' ((Http POST '/speak' (@{voice='alba';text='  '}|ConvertTo-Json)).Code -eq 400)
  Check 'text 601 chars -> 400' ((Http POST '/speak' (@{voice='alba';text=('a' * 601)}|ConvertTo-Json)).Code -eq 400)
  Check 'bad JSON -> 400' ((Http POST '/speak' 'not json').Code -eq 400)
  # --- 500 (forced by the test hook)
  Check 'synthesis failure -> 500 json error' (($r=Http POST '/speak' (@{voice='alba';text='[[fail]] x'}|ConvertTo-Json)).Code -eq 500 -and ($r.Body|ConvertFrom-Json).error) $r.Body
  Check 'still serving after a 500' ((Http POST '/speak' (@{voice='alba';text='Back up.'}|ConvertTo-Json)).Code -eq 200)

  # --- requests handled one at a time (two at once both succeed)
  $jobs = 1..2 | ForEach-Object { Start-Job { param($u,$b) try { (Invoke-WebRequest -Uri $u -Method Post -Body $b -ContentType 'application/json' -UseBasicParsing -TimeoutSec 60).StatusCode } catch { 0 } } -ArgumentList "$base/speak", (@{voice='anna';text=$ten}|ConvertTo-Json) }
  $codes = $jobs | Wait-Job | Receive-Job; $jobs | Remove-Job
  Check 'two simultaneous requests both 200' (($codes -join ',') -eq '200,200') ($codes -join ',')

  # --- binds 127.0.0.1 only
  $addr = (Get-NetTCPConnection -State Listen -OwningProcess $h1.Id -ErrorAction SilentlyContinue | Select-Object -Expand LocalAddress) -join ','
  Check 'listens on 127.0.0.1 only' ($addr -eq '127.0.0.1') "listen=$addr"
  # --- no window
  $h1.Refresh()
  $fs = [IO.File]::OpenRead($exe); $b = New-Object byte[] 512; $null=$fs.Read($b,0,512); $fs.Close()
  $pe = [BitConverter]::ToInt32($b,0x3C); $subsys = [BitConverter]::ToUInt16($b,$pe+24+68)
  Check 'no window (GUI subsystem, no main window)' ($subsys -eq 2 -and $h1.MainWindowHandle -eq 0) "subsystem=$subsys hwnd=$($h1.MainWindowHandle)"

  # --- metrics: 10-word line, 2 threads
  $null = Http POST '/speak' (@{voice='alba';text=$ten}|ConvertTo-Json)   # warm
  $h1.Refresh(); $cpu0 = $h1.TotalProcessorTime; $sw = [Diagnostics.Stopwatch]::StartNew()
  $sp = Http POST '/speak' (@{voice='alba';text=$ten}|ConvertTo-Json)
  $wall = $sw.Elapsed.TotalSeconds; $h1.Refresh(); $cpuUsed = ($h1.TotalProcessorTime - $cpu0).TotalSeconds
  $audioSec = ($sp.Raw.ToArray().Length - 44) / 2 / 24000.0
  $rtf = $audioSec / $wall
  $peakMB = [math]::Round($h1.PeakWorkingSet64 / 1MB, 0); $peakPriv = [math]::Round($h1.PeakPagedMemorySize64 / 1MB, 0)
  Start-Sleep 1; $h1.Refresh(); $i0 = $h1.TotalProcessorTime; Start-Sleep 5; $h1.Refresh(); $idle = ($h1.TotalProcessorTime - $i0).TotalSeconds / 5 * 100
  Write-Host ("METRIC 10-word line: {0:N2}s audio in {1:N2}s wall (first audio = whole WAV, non-streaming) RTF {2:N2}; cpu {3:N2}s = {4:N2} cores avg" -f $audioSec, $wall, $rtf, $cpuUsed, ($cpuUsed/$wall))
  Write-Host ("METRIC peak working set {0} MB, peak commit {1} MB, OS threads {2}, idle CPU {3:N2}% over 5s" -f $peakMB, $peakPriv, $h1.Threads.Count, $idle)
  Check 'first audio <= 1.5s' ($wall -le 1.5) ("{0:N2}s" -f $wall)
  Check 'RTF >= 1.5' ($rtf -ge 1.5) ("{0:N2}" -f $rtf)
  Check 'peak memory <= 500 MB' ($peakMB -le 500) "$peakMB MB"
  Check 'idle CPU ~0 (< 1%)' ($idle -lt 1) ("{0:N2}%" -f $idle)

  # --- WAV samples
  if ($WavDir) { New-Item -ItemType Directory -Force $WavDir | Out-Null
    foreach ($v in 'alba','george','marius') {
      $r = Http POST '/speak' (@{voice=$v;text=$line}|ConvertTo-Json)
      [IO.File]::WriteAllBytes((Join-Path $WavDir "$v.wav"), $r.Raw.ToArray()); Write-Host "WAV $v.wav $($r.Raw.Length) bytes" } }

  # --- shutdown within 2 s
  $sw = [Diagnostics.Stopwatch]::StartNew(); $r = Http POST '/shutdown'
  $exited = $h1.WaitForExit(2000); $t = $sw.Elapsed.TotalSeconds
  Check 'POST /shutdown -> 200 and exit within 2s' ($r.Code -eq 200 -and $exited) ("{0:N2}s" -f $t)

  # --- port taken -> exit code 3
  $squat = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, $Port); $squat.Start()
  $h2 = Start-Helper $Port $parent.Id; $ex = $h2.WaitForExit(5000)
  Check 'port taken -> exit code 3' ($ex -and $h2.ExitCode -eq 3) "exited=$ex code=$($h2.ExitCode)"
  $squat.Stop()

  # --- parent death -> exit within 5 s
  $p2 = Start-Process -PassThru -WindowStyle Hidden powershell -ArgumentList '-NoProfile','-Command','Start-Sleep 600'; $started += $p2
  $h3 = Start-Helper $Port $p2.Id; $null = Wait-Ready $Port
  $p2.Kill(); $sw = [Diagnostics.Stopwatch]::StartNew(); $ex = $h3.WaitForExit(5000)
  Check 'parent killed -> helper exits within 5s' $ex ("{0:N2}s" -f $sw.Elapsed.TotalSeconds)
  # parent pid already gone at start
  $h4 = Start-Helper $Port 999999; $ex = $h4.WaitForExit(5000)
  Check 'parent pid already gone -> exits within 5s' $ex
}
finally {
  foreach ($p in $started) { try { if (-not $p.HasExited) { $p.Kill() } } catch {} }
}
Write-Host "FAILED CHECKS: $fail"
exit $fail
