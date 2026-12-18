<#
 Rebuilds the OVERWATCH PocketTTS helper folder from pinned sources.
   tools\fetch-pockettts.ps1 -Target <dir>            -> <dir>\pockettts\ (pockettts-helper.exe, model\, voices\, ATTRIBUTION.md)
 Pinned: runner pockettts.cpp commit, Hugging Face repo revision, sha256 of both model files.
 Needs: git, cmake, MinGW-w64 g++ on PATH (to build the wrapper), internet. No login, no Python.
 On any failure: exits non-zero, names the file/step, and leaves NO half-filled <dir>\pockettts.
#>
param([Parameter(Mandatory)][string]$Target, [string]$Work)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Split-Path -Parent $here

$RunnerUrl    = 'https://github.com/ServeurpersoCom/pockettts.cpp.git'
$RunnerCommit = '0faec4668fb40dc363685d75343d5f9f5f08c978'
$HfRev        = 'b5a0115aee9658c110d747debb03edd548c4b9c7'
$HfBase       = "https://huggingface.co/Serveurperso/pocket-tts-GGUF/resolve/$HfRev"
$KeepVoices   = 'alba,anna,azelma,bill_boerst,caro_davy,charles,eponine,eve,fantine,george,jane,javert,marius,mary,michael,paul,peter_yearsley,stuart_bell,vera'
$FilteredVoicesSha = '8e5390b864f64e2fd379daf38636b7ca6503b49d13ba3afec6051e5b15cb6d6b'
$Files = @(
  @{ Name='pocket-tts-english_2026-09-Q4_K_M.gguf'; Dir='model';  Sha='9cea8fd54917adf73a8096137aacbcd25b9edbce9d6b268fcd19fbbe54af92ff'; Size=91403328 },
  @{ Name='pocket-tts-english_2026-09-voices.gguf'; Dir='voices'; Sha='574ac6ad22991a8c94937da870a962b48dfcce2c1c33276785a3383d538404ff'; Size=170216576 }
)

$final = Join-Path $Target 'pockettts'
if (-not $Work) { $Work = Join-Path ([IO.Path]::GetTempPath()) ("pt-fetch-" + [guid]::NewGuid().ToString('N').Substring(0,8)) }
$stage = Join-Path $Target ('.pockettts-staging-' + [guid]::NewGuid().ToString('N').Substring(0,8))
function Fail($msg) { throw $msg }
try {
  New-Item -ItemType Directory -Force $Work, $stage | Out-Null
  # 1. model + voices, sha256-checked
  foreach ($f in $Files) {
    $dir = Join-Path $stage $f.Dir; New-Item -ItemType Directory -Force $dir | Out-Null
    $dest = Join-Path $dir $f.Name
    try { Invoke-WebRequest -Uri "$HfBase/$($f.Name)" -OutFile $dest -UseBasicParsing } catch { Fail "download failed: $($f.Name): $($_.Exception.Message)" }
    $h = (Get-FileHash $dest -Algorithm SHA256).Hash.ToLower()
    if ($h -ne $f.Sha) { Fail "sha256 mismatch: $($f.Name) expected $($f.Sha) got $h" }
    Write-Host "ok  $($f.Name)  $((Get-Item $dest).Length) bytes  sha256 $h"
  }
  # 2. runner source at the pinned commit (git verifies object integrity), then the wrapper
  $src = Join-Path $Work 'src'
  git clone --quiet $RunnerUrl $src; if ($LASTEXITCODE) { Fail "git clone failed: $RunnerUrl" }
  git -C $src checkout --quiet $RunnerCommit; if ($LASTEXITCODE) { Fail "git checkout failed: $RunnerCommit" }
  git -C $src submodule update --init --recursive --quiet; if ($LASTEXITCODE) { Fail 'git submodule update failed (ggml)' }
  $head = (git -C $src rev-parse HEAD).Trim()
  if ($head -ne $RunnerCommit) { Fail "runner commit mismatch: $head" }
  $exe = Join-Path $stage 'pockettts-helper.exe'
  & (Join-Path $repoRoot 'helper/build-helper.ps1') -RunnerSrc $src -OutExe $exe -Work (Join-Path $Work 'build')
  if (-not (Test-Path $exe)) { Fail 'pockettts-helper.exe was not built' }
  # 2b. keep only the English voices whose licence allows it (drops jean/EARS and cosette/Expresso = CC BY-NC, and the non-English voices)
  $vf = Join-Path $stage 'voices/pocket-tts-english_2026-09-voices.gguf'; $vo = "$vf.filtered"
  # The helper is a GUI-subsystem exe, so PowerShell's & would not wait for it: wait explicitly and read its exit code.
  $p = Start-Process -FilePath $exe -ArgumentList @('--filter-voices', "`"$vf`"", "`"$vo`"", $KeepVoices) -Wait -PassThru -NoNewWindow
  if ($p.ExitCode -ne 0 -or -not (Test-Path $vo)) { Fail "voice filtering failed (exit $($p.ExitCode))" }
  $h = (Get-FileHash $vo -Algorithm SHA256).Hash.ToLower()
  if ($h -ne $FilteredVoicesSha) { Fail "sha256 mismatch: filtered voices file expected $FilteredVoicesSha got $h" }
  Move-Item $vo $vf -Force
  Copy-Item (Join-Path $repoRoot 'ATTRIBUTION.md') (Join-Path $stage 'ATTRIBUTION.md') -Force
  # 3. publish: replace the old folder only now that everything is complete
  if (Test-Path $final) { Remove-Item $final -Recurse -Force }
  Rename-Item $stage 'pockettts'
  Write-Host "done: $final"
  Get-ChildItem $final -Recurse -File | ForEach-Object { '{0,12}  {1}  {2}' -f $_.Length, (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.FullName.Substring($final.Length+1) }
}
catch {
  Write-Error "fetch-pockettts FAILED: $($_.Exception.Message)"
  exit 1
}
finally {
  if (Test-Path $stage) { Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue }
  if (Test-Path $Work) { Remove-Item $Work -Recurse -Force -ErrorAction SilentlyContinue }
}
