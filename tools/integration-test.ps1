# Lokale integratietest: gepubliceerde exe tegen een nep-release-server (HttpListener op localhost).
# Start de echte game NIET (alleen --dry-run); gebruikt geen echte game- of vanilla-bestanden.
param([string]$Exe = "C:\DEV\GamesDev\unreal-tournament-2004\work\build\release-0.2.0\launcher-publish\UT2004Online.exe",
      [string]$Work = "C:\DEV\GamesDev\unreal-tournament-2004\work\build\release-0.2.0\integration")
$ErrorActionPreference = "Continue"
$expVer = (Get-Content (Join-Path $PSScriptRoot "..\twofly.json") -Raw | ConvertFrom-Json).version   # verwachte launcher-versie = twofly.json
$expRe = [regex]::Escape($expVer)
$script:fail = 0
function Check($ok, $msg) { if ($ok) { Write-Host "PASS  $msg" } else { Write-Host "FAIL  $msg"; $script:fail++ } }
function Sha($b) { ([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($b))).Replace('-', '').ToLower() }

function Reset-Env($name) {
  $root = Join-Path $Work $name
  Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
  New-Item -ItemType Directory -Force "$root\mod\launcher", "$root\mod\System", "$root\state" | Out-Null
  Copy-Item $Exe "$root\mod\launcher\UT2004Online.exe"
  Set-Content "$root\mod\System\UT2004.exe" "fake-not-the-game"   # lege placeholder, geen echte game
  # synthetische Default.ini/DefUser.ini (geen inhoud van de game)
  Set-Content "$root\mod\System\Default.ini" "[Core.System]`r`nSavePath=../Save`r`nPaths=../System/*.u`r`n`r`n[WinDrv.WindowsClient]`r`nFullscreenViewportX=640`r`n"
  Set-Content "$root\mod\System\DefUser.ini" "[Screenshots]`r`nShotMask=Shot%c`r`n"
  return $root
}

# Fake release-inhoud
$port = 18000 + (Get-Random -Maximum 1000)
$base = "http://127.0.0.1:$port"
$ver = "9.9.9"
$zipPath = Join-Path $Work "fake.zip"
New-Item -ItemType Directory -Force $Work | Out-Null
Remove-Item $zipPath -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem
$za = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
foreach ($e in @(@("config/UT2004.ini.template", "[Fake]`nFromMod=1`n"), @("marker.txt", "mod-$ver"))) {
  $en = $za.CreateEntry($e[0]); $w = New-Object IO.StreamWriter($en.Open()); $w.Write($e[1]); $w.Dispose() }
$za.Dispose()
$zipBytes = [IO.File]::ReadAllBytes($zipPath)
$exeBytes = [IO.File]::ReadAllBytes($Exe) + [byte[]](1..64)   # andere hash, nog steeds een geldige PE
$script:badSums = $false
$zipName = "unreal-tournament-2004-online-$ver.zip"

$state = [hashtable]::Synchronized(@{ stop = $false; bad = $false })
$rs = [runspacefactory]::CreateRunspace(); $rs.Open()
$ps = [powershell]::Create(); $ps.Runspace = $rs
[void]$ps.AddScript({
  param($port, $base, $ver, $zipName, $zipBytes, $exeBytes, $zipSha, $exeSha, $st)
  $l = New-Object Net.HttpListener; $l.Prefixes.Add("http://127.0.0.1:$port/"); $l.Start()
  while (-not $st.stop) {
    $t = $l.GetContextAsync(); while (-not $t.Wait(200)) { if ($st.stop) { break } }
    if ($st.stop) { break }
    $c = $t.Result; $p = $c.Request.Url.AbsolutePath; $out = $null; $ct = "application/octet-stream"
    if ($p -eq "/repos/patatties/unreal-tournament-2004-online/releases/latest") {
      $ct = "application/json"
      $out = [Text.Encoding]::UTF8.GetBytes((@{ tag_name = "v$ver"; assets = @(
        @{ name = $zipName; browser_download_url = "$base/dl/$zipName" },
        @{ name = "UT2004Online.exe"; browser_download_url = "$base/dl/UT2004Online.exe" },
        @{ name = "checksums.txt"; browser_download_url = "$base/dl/checksums.txt" }) } | ConvertTo-Json -Depth 5))
    } elseif ($p -eq "/dl/$zipName") { $out = $zipBytes }
    elseif ($p -eq "/dl/UT2004Online.exe") { $out = $exeBytes }
    elseif ($p -eq "/dl/checksums.txt") {
      $zs = if ($st.bad) { "0" * 64 } else { $zipSha }
      $out = [Text.Encoding]::UTF8.GetBytes("$zs  $zipName`n$exeSha  UT2004Online.exe`n") }
    if ($out -eq $null) { $c.Response.StatusCode = 404; $c.Response.Close() }
    else { $c.Response.ContentType = $ct; $c.Response.OutputStream.Write($out, 0, $out.Length); $c.Response.Close() }
  }
  $l.Stop()
}).AddArgument($port).AddArgument($base).AddArgument($ver).AddArgument($zipName).AddArgument($zipBytes).AddArgument($exeBytes).AddArgument((Sha $zipBytes)).AddArgument((Sha $exeBytes)).AddArgument($state)
$handle = $ps.BeginInvoke()
Start-Sleep -Milliseconds 500

try {
  # 1. dry-run, geen update
  $r = Reset-Env "t1"
  $out = & "$r\mod\launcher\UT2004Online.exe" --dry-run --no-update --state-dir "$r\state" 2>&1 | Out-String
  Check ($out -match "\[dry-run\] cmd: .*System\\UT2004\.exe.* -ini=.*UT2004\.ini .*-userini=.* -abslog=") "1: dry-run toont commandoregel (-abslog)"
  Check ($out -match "__COMPAT_LAYER=.*HighDpiAware") "1: __COMPAT_LAYER bevat HighDpiAware"
  Check ((Get-Content "$r\state\config\UT2004.ini" -Raw) -match [regex]::Escape("SavePath=$r\state\saves")) "1: UT2004.ini uit Default.ini met SavePath in state"
  Check ((Get-Content "$r\state\config\User.ini" -Raw) -match "ShotMask=.*screenshots\\Shot%c") "1: User.ini met ShotMask naar state"
  Check ($out -match "versie: $expRe(-dev\+[0-9a-f]+)?\r?$" -or $out -match "versie: $expRe\b") "1: versie $expVer (release) of $expVer-dev+hash"
  Check (Test-Path "$r\state\cache\modversion.txt") "1: modversion.txt geschreven"
  Check (Test-Path "$r\state\logs\launcher.log") "1: launcher.log in state"
  Check (-not (Test-Path "$r\mod\launcher\UT2004Online.exe.old")) "1: geen .old"
  & $Exe --version | ForEach-Object { Check ($_ -match "^UT2004Online v$expRe") "1: --version: $_" }

  # 2. update tegen fake server
  $env:UT2004ONLINE_API_BASE = $base
  $r = Reset-Env "t2"
  $before = Sha ([IO.File]::ReadAllBytes("$r\mod\launcher\UT2004Online.exe"))
  $out = & "$r\mod\launcher\UT2004Online.exe" --dry-run --state-dir "$r\state" 2>&1 | Out-String
  Check (Test-Path "$r\mod\marker.txt") "2: mod uitgepakt in modmap"
  Check ((Get-Content "$r\mod\marker.txt") -eq "mod-$ver") "2: inhoud mod klopt"
  Check (Test-Path "$r\mod\launcher\UT2004Online.exe.old") "2: .old aanwezig na swap"
  $after = Sha ([IO.File]::ReadAllBytes("$r\mod\launcher\UT2004Online.exe"))
  Check ($after -ne $before -and $after -eq (Sha $exeBytes)) "2: nieuwe exe op zijn plek"
  Check ($out -match "\[dry-run\] cmd:") "2: herstart gaf dry-run uitvoer"
  Check ((Get-Content "$r\state\config\UT2004.ini" -Raw) -match "FromMod=1") "2: ini-template uit mod samengevoegd"
  Check ((Get-Content "$r\state\config\launcher.json" -Raw) -match $ver) "2: installedMod opgeslagen"
  Check ((Get-Content "$r\state\logs\launcher.log" -Raw) -match "SHA-256 ok") "2: SHA-256 gelogd"
  # volgende start: .old opruimen, geen nieuwe update
  $out = & "$r\mod\launcher\UT2004Online.exe" --dry-run --state-dir "$r\state" 2>&1 | Out-String
  Check (-not (Test-Path "$r\mod\launcher\UT2004Online.exe.old")) "2b: .old opgeruimd bij volgende start"
  Check ((Get-Content "$r\state\logs\launcher.log" -Raw) -match "Up-to-date") "2b: up-to-date gelogd"

  # 3. verkeerde checksum
  $state.bad = $true
  $r = Reset-Env "t3"
  $out = & "$r\mod\launcher\UT2004Online.exe" --dry-run --state-dir "$r\state" 2>&1 | Out-String
  Check (-not (Test-Path "$r\mod\marker.txt")) "3: bij checksum-mismatch niets uitgepakt"
  Check (-not (Test-Path "$r\mod\launcher\UT2004Online.exe.old")) "3: exe niet vervangen"
  Check ($out -match "\[dry-run\] cmd:") "3: game-start gaat toch door"
  Check ((Get-Content "$r\state\logs\launcher.log" -Raw) -match "klopt niet") "3: mismatch gelogd"
  $state.bad = $false

  # 4. env-var uitstel
  $r = Reset-Env "t4"
  $env:UT2004ONLINE_NO_UPDATE = "1"
  & "$r\mod\launcher\UT2004Online.exe" --dry-run --state-dir "$r\state" 2>&1 | Out-Null
  Remove-Item Env:UT2004ONLINE_NO_UPDATE
  Check (-not (Test-Path "$r\mod\marker.txt")) "4: UT2004ONLINE_NO_UPDATE=1 slaat update over"

  # 5. offline (poort dicht)
  $env:UT2004ONLINE_API_BASE = "http://127.0.0.1:1"
  $r = Reset-Env "t5"
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $out = & "$r\mod\launcher\UT2004Online.exe" --dry-run --state-dir "$r\state" 2>&1 | Out-String
  Check ($out -match "\[dry-run\] cmd:" -and $sw.Elapsed.TotalSeconds -lt 10) "5: offline start gewoon door ($([int]$sw.Elapsed.TotalMilliseconds) ms)"
  Remove-Item Env:UT2004ONLINE_API_BASE
}
finally {
  $state.stop = $true; Start-Sleep -Milliseconds 400
  $ps.Dispose(); $rs.Dispose()
  Remove-Item Env:UT2004ONLINE_API_BASE -ErrorAction SilentlyContinue
}
Write-Host "Mislukt: $script:fail"
exit $script:fail
