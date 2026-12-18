<#
 Builds pockettts-helper.exe on top of a pinned pockettts.cpp source tree (CPU only, static, no console window).
 Needs cmake and a MinGW-w64 gcc/g++ (or Ninja) on PATH.
 Usage: build-helper.ps1 -RunnerSrc <dir with pockettts.cpp checkout + submodules> -OutExe <path\pockettts-helper.exe> -Work <build dir>
#>
param([Parameter(Mandatory)][string]$RunnerSrc, [Parameter(Mandatory)][string]$OutExe, [Parameter(Mandatory)][string]$Work)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
# 1. thread-cap patch (idempotent)
$ErrorActionPreference = 'Continue'
git -C $RunnerSrc apply --check --reverse "$here/threads.patch" 2>&1 | Out-Null
$already = ($LASTEXITCODE -eq 0)
$ErrorActionPreference = 'Stop'
if (-not $already) { git -C $RunnerSrc apply "$here/threads.patch"; if ($LASTEXITCODE) { throw 'threads.patch failed' } }
# 2. wrapper source + CMake target
Copy-Item "$here/pockettts-helper.cpp" "$RunnerSrc/tools/pockettts-helper.cpp" -Force
$cm = Get-Content "$RunnerSrc/CMakeLists.txt" -Raw
if ($cm -notmatch 'pockettts-helper') {
  $cm += @"

# OVERWATCH helper (added by helper/build-helper.ps1)
add_executable(pockettts-helper tools/pockettts-helper.cpp)
target_link_libraries(pockettts-helper PRIVATE pocket-core httplib yyjson)
target_include_directories(pockettts-helper PRIVATE `${CMAKE_SOURCE_DIR}/vendor/yyjson `${GGML_SOURCE_DIR}/include)
link_ggml_backends(pockettts-helper)
if(WIN32)
  target_link_options(pockettts-helper PRIVATE -static -mwindows)
  target_link_libraries(pockettts-helper PRIVATE ws2_32)
endif()
"@
  Set-Content "$RunnerSrc/CMakeLists.txt" $cm -NoNewline
}
# 3. configure + build (CPU only)
$gen = if (Get-Command ninja -ErrorAction SilentlyContinue) { 'Ninja' } else { 'MinGW Makefiles' }
cmake -S $RunnerSrc -B $Work -G $gen -DCMAKE_BUILD_TYPE=Release -DGGML_NATIVE=OFF -DGGML_AVX2=ON -DGGML_FMA=ON -DGGML_F16C=ON -DGGML_OPENMP=OFF -DGGML_CUDA=OFF -DGGML_VULKAN=OFF -DGGML_BACKEND_DL=OFF -DBUILD_SHARED_LIBS=OFF "-DCMAKE_CXX_FLAGS=-D_WIN32_WINNT=0x0A00 -DWINVER=0x0A00" "-DCMAKE_C_FLAGS=-D_WIN32_WINNT=0x0A00"
if ($LASTEXITCODE) { throw 'cmake configure failed' }
cmake --build $Work --target pockettts-helper -j 4
if ($LASTEXITCODE) { throw 'cmake build failed' }
$built = Join-Path $Work 'pockettts-helper.exe'
if (-not (Test-Path $built)) { throw "missing $built" }
New-Item -ItemType Directory -Force (Split-Path -Parent $OutExe) | Out-Null
Copy-Item $built $OutExe -Force
