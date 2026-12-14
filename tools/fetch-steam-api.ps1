#Requires -Version 5.1
<#
.SYNOPSIS
    Haalt steam_api64.dll (Steamworks SDK 1.65, door Valve ondertekend) op voor de Steam-sidecar.

.DESCRIPTION
    De dll komt nooit in git. Bron: de vastgezette release 2025.165.0 van Steamworks.NET (rlabrecque, MIT), die
    Valve's herdistribueerbare steam_api64.dll bevat. Zowel de zip als de dll worden tegen een vaste SHA-256
    gecontroleerd; klopt er iets niet, dan stopt het script. Het resultaat wordt gecached in <repo>\build\steam\.

.PARAMETER OutDir
    Waar steam_api64.dll naartoe gekopieerd wordt (bv. de publish-map naast UT2004Online.exe).
#>
param([string]$OutDir)
$ErrorActionPreference = 'Stop'

$Tag     = '2025.165.0'
$ZipName = "Steamworks.NET-Standalone_$Tag.zip"
$Url     = "https://github.com/rlabrecque/Steamworks.NET/releases/download/$Tag/$ZipName"
$ZipSha  = '9b86dda48b257013a350c8fea87edf3ab3f6f8fd6a812563fddec73fb1189fee'
$DllSha  = 'e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d'

$repo  = Split-Path $PSScriptRoot -Parent
$cache = Join-Path $repo 'build\steam'
$dll   = Join-Path $cache 'steam_api64.dll'
New-Item -ItemType Directory -Force $cache | Out-Null

function Get-Sha([string]$p) { (Get-FileHash $p -Algorithm SHA256).Hash.ToLowerInvariant() }

if (-not (Test-Path $dll) -or (Get-Sha $dll) -ne $DllSha) {
    $zip = Join-Path $cache $ZipName
    if (-not (Test-Path $zip) -or (Get-Sha $zip) -ne $ZipSha) {
        Write-Host "Downloaden: $Url"
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $Url -OutFile $zip -UseBasicParsing
    }
    $got = Get-Sha $zip
    if ($got -ne $ZipSha) { Remove-Item $zip -Force; throw "SHA-256 van $ZipName klopt niet ($got)." }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $z = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $e = $z.Entries | Where-Object { $_.FullName -eq 'Windows-x64/steam_api64.dll' }
        if (-not $e) { throw 'Windows-x64/steam_api64.dll niet in de zip.' }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $dll, $true)
    } finally { $z.Dispose() }
    $got = Get-Sha $dll
    if ($got -ne $DllSha) { Remove-Item $dll -Force; throw "SHA-256 van steam_api64.dll klopt niet ($got)." }
}
$sig = Get-AuthenticodeSignature $dll
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'O=Valve Corp') { throw "steam_api64.dll is niet geldig door Valve ondertekend ($($sig.Status))." }

if ($OutDir) {
    New-Item -ItemType Directory -Force $OutDir | Out-Null
    Copy-Item $dll $OutDir -Force
    Write-Host "steam_api64.dll -> $OutDir"
}
$dll
