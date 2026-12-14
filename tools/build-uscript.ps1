#Requires -Version 5.1
<#
.SYNOPSIS
    Bouwt de UnrealScript-package UT2004Online reproduceerbaar tegen een UT2004-install.

.DESCRIPTION
    - Kopieert <GameDir>\System naar een eigen bouwmap (StageDir\System), zodat de install
      zelf nooit wordt aangeraakt (geen .u, ini of log in de game-map).
    - Maakt een eigen ini (build.ini) op basis van Default.ini: Paths wijzen naar de content
      van <GameDir> en EditPackages krijgt UT2004Online erbij. ServerPackages blijft ongemoeid.
    - Kopieert src\UT2004Online naar de bouwmap en zet de versie in UT2004OnlineVersion.uc:
        * HEAD heeft exact tag vX.Y.Z  -> "mod vX.Y.Z"
        * anders                       -> "mod v<Version>-dev+<korte hash>"
    - Draait "UCC make" headless en kopieert UT2004Online.u naar OutDir.

.PARAMETER GameDir
    UT2004-install met System\UCC.exe (OldUnreal 3374 aanbevolen).
.PARAMETER OutDir
    Map voor de gebouwde UT2004Online.u (wordt aangemaakt).
.PARAMETER Release
    Release-build: versietekst is exact "mod v<Version>" (zonder -dev en hash), ook als er nog geen tag is.
.PARAMETER StageDir
    Bouwmap (kopie van System + bronnen). Standaard: <OutDir>\stage.
.PARAMETER Version
    Basisversie (semver) voor dev-builds. Standaard: versie uit twofly.json in de repo-root,
    anders 0.1.0.

.EXAMPLE
    .\tools\build-uscript.ps1 -GameDir C:\Games\UT2004 -OutDir C:\build\fase-3
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$GameDir,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [string]$StageDir,
    [string]$Version,
    [switch]$Release
)

$ErrorActionPreference = 'Stop'
$Package  = 'UT2004Online'
$RepoRoot = Split-Path -Parent $PSScriptRoot
$SrcDir   = Join-Path $RepoRoot "src\$Package"

$GameDir = (Resolve-Path $GameDir).Path
$GameSys = Join-Path $GameDir 'System'
if (-not (Test-Path (Join-Path $GameSys 'UCC.exe'))) { throw "Geen System\UCC.exe in $GameDir" }
if (-not (Test-Path (Join-Path $SrcDir 'Classes'))) { throw "Bronmap ontbreekt: $SrcDir\Classes" }

New-Item -ItemType Directory -Force $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
if (-not $StageDir) { $StageDir = Join-Path $OutDir 'stage' }
New-Item -ItemType Directory -Force $StageDir | Out-Null
$StageDir = (Resolve-Path $StageDir).Path
if ($StageDir.TrimEnd('\') -ieq $GameDir.TrimEnd('\')) { throw 'StageDir mag niet de game-map zelf zijn.' }
$StageSys = Join-Path $StageDir 'System'

# --- Versie bepalen ---------------------------------------------------------
if (-not $Version) {
    $Version = '0.1.0'
    $tf = Join-Path $RepoRoot 'twofly.json'
    if (Test-Path $tf) {
        try { $v = (Get-Content $tf -Raw | ConvertFrom-Json).version; if ($v) { $Version = $v } } catch { }
    }
}
function Invoke-GitQuiet([string[]]$GitArgs) {
    # Windows PowerShell 5.1 maakt van stderr een fout; daarom hier tijdelijk 'Continue'.
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { $r = & git -C $RepoRoot @GitArgs 2>$null; if ($LASTEXITCODE -eq 0) { "$r".Trim() } else { '' } }
    catch { '' } finally { $ErrorActionPreference = $old }
}
$hash = Invoke-GitQuiet @('rev-parse', '--short=7', 'HEAD')
if (-not $hash) { $hash = 'nogit' }
$exactTag = Invoke-GitQuiet @('describe', '--tags', '--exact-match', 'HEAD')
if ($Release) {
    $VersionText = "mod v$Version"
} elseif ($exactTag -and $exactTag -match '^v(\d+\.\d+\.\d+)$') {
    $VersionText = "mod v$($Matches[1])"
} else {
    $VersionText = "mod v$Version-dev+$hash"
}
Write-Host "Versie: $VersionText"

# --- System kopieren naar de bouwmap ---------------------------------------
Write-Host "System kopieren naar $StageSys ..."
& robocopy $GameSys $StageSys /E /NFL /NDL /NJH /NJS /NP /XF *.log "$Package.u" "$Package.ucl" | Out-Null
if ($LASTEXITCODE -ge 8) { throw "robocopy mislukt ($LASTEXITCODE)" }

# --- build.ini maken ---------------------------------------------------------
$content = $GameDir.Replace('\', '/')
$ini = foreach ($l in Get-Content (Join-Path $StageSys 'Default.ini')) {
    if ($l -match '^Paths=\.\./(\w+)/(.*)$' -and $Matches[1] -ne 'System') { "Paths=$content/$($Matches[1])/$($Matches[2])" }
    elseif ($l -match '^(KarmaPath|MusicPath|SpeechPath)=\.\./(\w+)$') { "$($Matches[1])=$content/$($Matches[2])" }
    else { $l }
}
# EditPackages=UT2004Online direct na de laatste EditPackages-regel
$lastEdit = -1
for ($i = 0; $i -lt $ini.Count; $i++) { if ($ini[$i] -match '^EditPackages=') { $lastEdit = $i } }
if ($lastEdit -lt 0) { throw 'Geen EditPackages in Default.ini gevonden.' }
$ini = @($ini[0..$lastEdit]) + "EditPackages=$Package" + @($ini[($lastEdit + 1)..($ini.Count - 1)])
$BuildIni = Join-Path $StageSys 'build.ini'
$ini | Set-Content $BuildIni -Encoding ASCII

# --- Bronnen klaarzetten + versie injecteren --------------------------------
$StagePkg = Join-Path $StageDir $Package
if (Test-Path $StagePkg) { Remove-Item $StagePkg -Recurse -Force }
New-Item -ItemType Directory -Force (Join-Path $StagePkg 'Classes') | Out-Null
Copy-Item (Join-Path $SrcDir 'Classes\*.uc') (Join-Path $StagePkg 'Classes')
$verFile = Join-Path $StagePkg 'Classes\UT2004OnlineVersion.uc'
$verSrc  = Get-Content $verFile -Raw
$escaped = $VersionText.Replace('\', '\\').Replace('"', '\"')
$verSrc  = [regex]::Replace($verSrc, 'VersionText="[^"]*"', "VersionText=`"$escaped`"")
[IO.File]::WriteAllText($verFile, $verSrc, (New-Object Text.ASCIIEncoding))

# --- Compileren ---------------------------------------------------------------
Remove-Item (Join-Path $StageSys "$Package.u") -ErrorAction SilentlyContinue
$log = Join-Path $OutDir 'ucc-make.log'
Push-Location $StageSys
$oldEap = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
try {
    $out = & (Join-Path $StageSys 'UCC.exe') make "-ini=$BuildIni" -nohomedir -silent "-log=$log" 2>&1
    $code = $LASTEXITCODE
} finally { $ErrorActionPreference = $oldEap; Pop-Location }
$out | Out-String | Write-Verbose

$built = Join-Path $StageSys "$Package.u"
if (-not (Test-Path $built)) {
    $out | Select-Object -Last 30 | ForEach-Object { Write-Host $_ }
    throw "UCC make mislukt (exitcode $code); zie $log"
}
Copy-Item $built $OutDir -Force
Set-Content (Join-Path $OutDir "$Package.version.txt") $VersionText -Encoding ASCII
$sha = (Get-FileHash (Join-Path $OutDir "$Package.u") -Algorithm SHA256).Hash.ToLower()
Write-Host "Klaar: $OutDir\$Package.u ($VersionText, sha256 $sha)"
