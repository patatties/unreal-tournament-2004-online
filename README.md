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
