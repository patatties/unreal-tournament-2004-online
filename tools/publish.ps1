# Bouwt UT2004Online.exe (NativeAOT, anders self-contained single-file trimmed).
param([string]$Out = "C:\DEV\GamesDev\unreal-tournament-2004\work\build\fase-4\publish", [switch]$Release, [switch]$NoAot)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$hash = (git -C $root rev-parse --short HEAD).Trim()
$props = @("-p:GitHash=$hash")
if ($Release) { $props += "-p:ReleaseBuild=true" }
$proj = Join-Path $root "src\Launcher\UT2004Online.csproj"
Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue
if (-not $NoAot) {
  dotnet publish $proj -c Release -r win-x64 -o $Out -p:PublishAot=true @props
  if ($LASTEXITCODE -eq 0) { exit 0 }
  Write-Warning "NativeAOT mislukt, fallback naar single-file."
}
dotnet publish $proj -c Release -r win-x64 -o $Out --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true @props
