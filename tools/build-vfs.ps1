# Bouwt ut2004vfs.dll (x64, statische CRT) in de opgegeven map. De game (OldUnreal 3374) is 64-bit.
param([string]$Out = "C:\DEV\GamesDev\unreal-tournament-2004\work\build\vfs", [string]$Config = "Release")
$ErrorActionPreference = "Stop"
$mod = Split-Path $PSScriptRoot -Parent
$vcvars = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvarsall.bat"
$cmake = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe"
$ninja = "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe"
New-Item -ItemType Directory -Force $Out | Out-Null
$cmd = "call `"$vcvars`" x64 >nul && `"$cmake`" -S `"$mod`" -B `"$Out`" -G Ninja `"-DCMAKE_BUILD_TYPE=$Config`" `"-DCMAKE_MAKE_PROGRAM=$ninja`" && `"$cmake`" --build `"$Out`""
& cmd.exe /d /c $cmd
if ($LASTEXITCODE) { throw "VFS build mislukt" }
$dll = Join-Path $Out "ut2004vfs.dll"
if (-not (Test-Path $dll)) { throw "ut2004vfs.dll niet gemaakt" }
Write-Host "vfs: $((Get-Item $dll).Length) bytes -> $dll"
