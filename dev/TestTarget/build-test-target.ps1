# build-test-target.ps1 - build dev TestTarget (x64, no CRT, no Windows SDK)
#
# Reuses Native/hook/build/x64/kernel32-min.lib and generates user32-min.lib
# from user32-min.def, then compiles+links test-target.exe.
#
# Usage: pwsh -File dev/TestTarget/build-test-target.ps1
# Output: dev/TestTarget/build/x64/test-target.exe
#
# NOTE: keep this file ASCII-only.

$ErrorActionPreference = 'Stop'

$td = Split-Path -Parent $MyInvocation.MyCommand.Path
$repo = Split-Path -Parent (Split-Path -Parent $td)   # dev/TestTarget -> .. (kill-ani root)
$vc = 'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path $vc)) { throw "vcvars64.bat not found: $vc" }

$kernel32Min = Join-Path $repo 'Native\hook\build\x64\kernel32-min.lib'
if (-not (Test-Path $kernel32Min)) { throw "kernel32-min.lib not found: $kernel32Min (run Native/hook/build-hook.ps1 first)" }

$outDir = Join-Path $td 'build\x64'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Push-Location $td
try {
    $cmd1 = "call `"$vc`" >nul 2>&1 && lib /nologo /def:user32-min.def /out:build\x64\user32-min.lib /machine:x64"
    Write-Host "==> lib user32-min.lib"
    cmd /c $cmd1
    if ($LASTEXITCODE -ne 0) { throw "lib failed, exit=$LASTEXITCODE" }

    $cmd2 = "call `"$vc`" >nul 2>&1 && cl /nologo /std:c11 /O2 /GS- /W3 /c test-target.c /Fotest-target.obj"
    Write-Host "==> cl test-target.c"
    cmd /c $cmd2
    if ($LASTEXITCODE -ne 0) { throw "cl failed, exit=$LASTEXITCODE" }

    $cmd3 = "call `"$vc`" >nul 2>&1 && link /nologo /SUBSYSTEM:WINDOWS /ENTRY:WinMain /NODEFAULTLIB /MACHINE:X64 /OUT:`"$outDir\test-target.exe`" test-target.obj build\x64\user32-min.lib `"$kernel32Min`""
    Write-Host "==> link test-target.exe"
    cmd /c $cmd3
    if ($LASTEXITCODE -ne 0) { throw "link failed, exit=$LASTEXITCODE" }

    Remove-Item test-target.obj -ErrorAction SilentlyContinue
    $exe = Join-Path $outDir 'test-target.exe'
    if (-not (Test-Path $exe)) { throw "output not generated: $exe" }
    Write-Host "OK: $exe ($((Get-Item $exe).Length) bytes)"
}
finally { Pop-Location }