# build-hook.ps1 - build kill-ani native hook.dll (x64, no CRT, no Windows SDK)
#
# Approach: there is no Windows SDK on this machine (no user32.lib/kernel32.lib),
# and .def IMPORTS is not supported on x64 (LNK4017). So we generate a minimal
# kernel32 import library from kernel32-min.def with lib.exe, then link against it.
#
# Requires: Visual Studio Build Tools with MSVC x64 toolchain.
# Usage: pwsh -File Native/hook/build-hook.ps1
# Output: Native/hook/build/x64/hook.dll
#
# NOTE: keep this file ASCII-only (PowerShell on zh-CN Windows misreads
# UTF-8-without-BOM as GBK and Chinese comments break parsing).

$ErrorActionPreference = 'Stop'

$hookDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$vc = 'C:\Program Files (x86)\Microsoft Visual Studio\18\BuildTools\VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path $vc)) { throw "vcvars64.bat not found: $vc (need VS Build Tools MSVC x64 component)" }

$outDir = Join-Path $hookDir 'build\x64'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

Push-Location $hookDir
try {
    # #1: import lib for kernel32 (minimal, symbols listed in kernel32-min.def)
    $cmd1 = "call `"$vc`" >nul 2>&1 && lib /nologo /def:kernel32-min.def /out:build\x64\kernel32-min.lib /machine:x64"
    Write-Host "==> lib kernel32-min.lib"
    cmd /c $cmd1
    if ($LASTEXITCODE -ne 0) { throw "lib failed, exit=$LASTEXITCODE" }

    # #2: compile hook.c  (cl: /GS- avoids CRT __security_cookie dependency)
    $cmd2 = "call `"$vc`" >nul 2>&1 && cl /nologo /std:c11 /O2 /GS- /W3 /c hook.c /Fohook.obj"
    Write-Host "==> cl hook.c"
    cmd /c $cmd2
    if ($LASTEXITCODE -ne 0) { throw "cl failed, exit=$LASTEXITCODE" }

    # #3: link hook.dll (no CRT: /NODEFAULTLIB, /ENTRY:DllMain)
    $cmd3 = "call `"$vc`" >nul 2>&1 && link /nologo /DLL /NODEFAULTLIB /ENTRY:DllMain /MACHINE:X64 /OUT:`"$outDir\hook.dll`" hook.obj build\x64\kernel32-min.lib"
    Write-Host "==> link hook.dll"
    cmd /c $cmd3
    if ($LASTEXITCODE -ne 0) { throw "link failed, exit=$LASTEXITCODE" }

    Remove-Item hook.obj -ErrorAction SilentlyContinue
    $dll = Join-Path $outDir 'hook.dll'
    if (-not (Test-Path $dll)) { throw "output not generated: $dll" }
    $size = (Get-Item $dll).Length
    Write-Host "OK: $dll ($size bytes)"
}
finally { Pop-Location }