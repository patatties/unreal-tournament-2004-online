# Bouwt UT2004Online.exe (NativeAOT, anders self-contained single-file trimmed), ut2004vfs.dll (x64) en zet steam_api64.dll ernaast.
param([string]$Out = "C:\DEV\GamesDev\unreal-tournament-2004\work\build\fase-4\publish", [switch]$Release, [switch]$NoAot, [switch]$NoSteamApi, [switch]$NoVfs)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$hash = "unknown"
try {
  $git = "C:\Program Files\Git\cmd\git.exe"
  if (-not (Test-Path $git)) { $git = "git" }
  $h = (& $git -C $root rev-parse --short HEAD 2>$null | Select-Object -First 1)
  if ($h) { $hash = $h.Trim() }
} catch { }
$props = @("-p:GitHash=$hash")
if ($Release) { $props += "-p:ReleaseBuild=true" }
$proj = Join-Path $root "src\Launcher\UT2004Online.csproj"
Remove-Item $Out -Recurse -Force -ErrorAction SilentlyContinue

function Add-SteamApi {
  # Steam-sidecar (fase 6): Valve's steam_api64.dll naast de launcher. Nooit in git; vastgezet + SHA-256 (zie fetch-steam-api.ps1).
  if (-not $NoSteamApi) { & (Join-Path $PSScriptRoot "fetch-steam-api.ps1") -OutDir $Out | Out-Null }
}
function Add-Vfs {
  # VFS-DLL voor de repack: leest vanilla rechtstreeks uit de .bins (eigen code, x64).
  if ($NoVfs) { return }
  $vfsOut = Join-Path $Out "vfs"
  New-Item -ItemType Directory -Force $vfsOut | Out-Null
  & (Join-Path $PSScriptRoot "build-vfs.ps1") -Out (Join-Path $Out "vfs-build") | Out-Null
  Copy-Item (Join-Path $Out "vfs-build\ut2004vfs.dll") (Join-Path $vfsOut "ut2004vfs.dll") -Force
}

if (-not $NoAot) {
  dotnet publish $proj -c Release -r win-x64 -o $Out -p:PublishAot=true @props
  if ($LASTEXITCODE -eq 0) { Add-SteamApi; Add-Vfs; exit 0 }
  Write-Warning "NativeAOT mislukt, fallback naar single-file."
}
dotnet publish $proj -c Release -r win-x64 -o $Out --self-contained -p:PublishSingleFile=true -p:PublishTrimmed=true -p:EnableCompressionInSingleFile=true @props
if ($LASTEXITCODE -eq 0) { Add-SteamApi; Add-Vfs }
