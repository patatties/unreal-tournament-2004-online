<#
.SYNOPSIS
  Builds the release assets of the version in twofly.json: the mod zip, UT2004Online.exe, the starter of the repack,
  twofly.json and checksums.txt. Our own programs are signed right after the build, before anything is packed or hashed:
  every byte written to them later breaks the signature. Without a valid signature there is no release. Publishes nothing.
.PARAMETER Out       Folder for the assets (emptied first).
.PARAMETER Build     Build folder.
.PARAMETER GameDir   UT2004 install with System\UCC.exe (only read).
.PARAMETER Icon      Icon of the starter (repack\tools\make-icon.ps1).
.PARAMETER Repack    The repack repo, for the source of the starter.
.PARAMETER SignTool  Script that signs the files it gets and ends with 0 when all signatures are right.
#>
param([Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Build, [Parameter(Mandatory)][string]$GameDir, [Parameter(Mandatory)][string]$Icon,
  [string]$Repack = "$PSScriptRoot\..\..\repack", [string]$SignTool = 'C:\DEV\GamesDev\twofly\tools\sign.ps1')
$ErrorActionPreference = 'Stop'
$mod = Split-Path $PSScriptRoot
$version = (Get-Content -Raw "$mod\twofly.json" | ConvertFrom-Json).version
if (Test-Path $Build) { Remove-Item -Recurse -Force $Build }
$pkg = "$Build\package"
New-Item -ItemType Directory -Force "$pkg\launcher", "$pkg\vfs", "$pkg\System", "$pkg\config" | Out-Null

& "$PSScriptRoot\publish.ps1" -Out "$Build\launcher" -Release
if (-not (Test-Path "$Build\launcher\vfs\ut2004vfs.dll")) { throw 'launcher build failed' }
& "$PSScriptRoot\build-uscript.ps1" -GameDir $GameDir -OutDir "$Build\uscript" -Release
dotnet publish "$Repack\src\Stub\Stub.csproj" -c Release -o "$Build\stub" --nologo -v q "-p:RepackIcon=$((Resolve-Path $Icon).Path)" "-p:ModVersionAtBuild=$version"
if ($LASTEXITCODE) { throw 'starter build failed' }
Copy-Item "$Build\launcher\UT2004Online.exe", "$Build\launcher\steam_api64.dll" "$pkg\launcher"
Copy-Item "$Build\launcher\vfs\ut2004vfs.dll" "$pkg\vfs"
Copy-Item "$Build\uscript\UT2004Online.u" "$pkg\System"
Copy-Item "$mod\config\*" "$pkg\config"
Copy-Item "$mod\twofly.json", "$mod\README.md", "$mod\LICENSE", "$mod\THIRD-PARTY-NOTICES.md" $pkg

# steam_api64.dll is Valve's and has Valve's signature.
$own = "$pkg\launcher\UT2004Online.exe", "$pkg\vfs\ut2004vfs.dll", "$Build\stub\UT2004RepackStub.exe"
foreach ($f in $own[0], $own[2]) { if ((Get-Item $f).VersionInfo.ProductVersion -ne $version) { throw "$f does not say version $version" } }
$todo = @($own | Where-Object { (Get-AuthenticodeSignature -LiteralPath $_).Status -ne 'Valid' })
if ($todo) {
  & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $SignTool @todo
  if ($LASTEXITCODE) { throw "signing failed or is not set up (exit $LASTEXITCODE): no release without signatures" }
}
foreach ($f in $own) { if ((Get-AuthenticodeSignature -LiteralPath $f).Status -ne 'Valid') { throw "$f has no valid signature" } }

if (Test-Path $Out) { Remove-Item -Recurse -Force $Out }
$Out = (New-Item -ItemType Directory -Force $Out).FullName
Add-Type -AssemblyName System.IO.Compression
$zip = "unreal-tournament-2004-online-$version.zip"
$fs = [IO.File]::Create("$Out\$zip"); $za = New-Object IO.Compression.ZipArchive($fs, [IO.Compression.ZipArchiveMode]::Create)
$root = (Resolve-Path $pkg).Path
foreach ($f in Get-ChildItem -Recurse -File $root | Sort-Object FullName) {
  $s = $za.CreateEntry(($f.FullName.Substring($root.Length + 1) -replace '\\', '/'), [IO.Compression.CompressionLevel]::Optimal).Open()
  $b = [IO.File]::ReadAllBytes($f.FullName); $s.Write($b, 0, $b.Length); $s.Close()
}
$za.Dispose(); $fs.Close()
Copy-Item $own[0] $Out
Copy-Item $own[2] "$Out\ut2004-repack-stub-$version.exe"
Copy-Item "$mod\twofly.json" $Out
$sums = foreach ($n in $zip, 'UT2004Online.exe', "ut2004-repack-stub-$version.exe", 'twofly.json') { "$((Get-FileHash "$Out\$n" -Algorithm SHA256).Hash.ToLower())  $n" }
[IO.File]::WriteAllText("$Out\checksums.txt", ($sums -join "`n") + "`n")
Get-ChildItem $Out | ForEach-Object { '{0,-44} {1,12:N0} bytes' -f $_.Name, $_.Length }
