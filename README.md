# Unreal Tournament 2004 Online

Moderniseringsmod voor Unreal Tournament 2004, onderdeel van TwoFly. Bevat nooit originele gamebestanden.

## Launcher (`UT2004Online.exe`)

De launcher start UT2004 met de mod, houdt zichzelf en de mod bij via GitHub-releases en bewaart alle state in
`Documenten\My Games\Unreal Tournament 2004\` (`config\`, `saves\`, `logs\`, `cache\`). Er wordt nooit naast de exe geschreven.

Gebruik: `UT2004Online.exe [opties] [-- extra game-argumenten]`

| Optie | Betekenis |
|---|---|
| `--game-dir <pad>` | Map met de UT2004-installatie. Anders `config\launcher.json`, anders de map boven `launcher\`. |
| `--game-exe <pad>` | Exe-pad (absoluut of relatief aan de game-map). Standaard: `System64\UT2004.exe`, dan `System\UT2004.exe`. |
| `--mod-dir <pad>` | Map van de mod (standaard de map boven `launcher\`). |
| `--no-update` | Sla de update-controle over; ook via omgevingsvariabele `UT2004ONLINE_NO_UPDATE=1`. |
| `--test` | Windowed, `-nosound`, game start geminimaliseerd zonder focus te stelen. |
| `--windowed` | Start in een venster. |
| `--dry-run` | Toon de commandoregel en stop zonder de game te starten. |
| `--version` | Toon het versienummer (`vX.Y.Z-dev+hash` bij niet-release builds). |

De game krijgt `-ini=`, `-userini=` en `-log=` naar de state-map. Bij de eerste start worden `UT2004.ini` en `User.ini` uit
`<mod>\config\` gekopieerd (als ze bestaan). Argumenten na `--` gaan ongewijzigd naar de game.

Updates: bij het starten wordt de laatste release opgevraagd (timeout 3 s). Is die nieuwer, dan worden `unreal-tournament-2004-online-<versie>.zip`
en `UT2004Online.exe` gedownload, gecontroleerd tegen `checksums.txt` (SHA-256) en toegepast; de lopende exe wordt eerst hernoemd naar `.old`.
Is de installatiemap niet beschrijfbaar, dan wordt de mod uitgepakt in `cache\mod\<versie>\`. Offline of geen release: gewoon doorstarten.

Bouwen en testen:
```
dotnet test tests\Launcher.Tests
powershell -ExecutionPolicy Bypass -File tools\publish.ps1 [-Release]
powershell -ExecutionPolicy Bypass -File tools\integration-test.ps1
```
(`UT2004ONLINE_API_BASE` overschrijft de API-URL; alleen voor tests.)

## Release-indeling (v0.1.0)

Assets van een GitHub-release: `unreal-tournament-2004-online-<versie>.zip`, `UT2004Online.exe` (los, voor zelf-update van de launcher), `twofly.json` en `checksums.txt` (SHA-256 per asset, formaat `<hash>  <bestand>`).

De zip wordt uitgepakt in de **mod-map** (de map boven `launcher\`; in TwoFly-modus ook de spelmap):

```
launcher\UT2004Online.exe     (entry in twofly.json; bij zelf-update wordt de lopende exe overgeslagen en via het losse asset vervangen)
System\UT2004Online.u         (UnrealScript-package met het versielabel in het hoofdmenu)
config\UT2004.ini.template, config\User.ini.template, config\README.md
twofly.json, README.md, LICENSE
```

De zip bevat nooit bestanden van de game of van OldUnreal.

### `twofly.json`: `requires_vanilla`

`files` zijn bestanden die in de spelmap moeten bestaan (pad met `/`). Bij `sha256` is de waarde per bestand een **lijst met geaccepteerde hashes** (een van de drie moet kloppen), omdat de exe per versie verschilt: retail 3186 (cd), Epic 3369 en OldUnreal 3374 RC3 64-bit. De mod is getest met 3374 (zie `config\README.md`).

| Hash (SHA-256 van `System\UT2004.exe`) | Versie |
|---|---|
| `d92e0ba9...075c` | retail 3186 |
| `df3dc8b4...cf9d` | Epic-patch 3369 |
| `5dc59475...6a5c` | OldUnreal 3374 RC3, 64-bit |
