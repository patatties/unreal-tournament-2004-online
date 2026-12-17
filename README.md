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
| `--no-steam` | Geen Steam (ook via `UT2004ONLINE_STEAM=off`). LAN en internet werken gewoon. |
| `--steam-check` | Controleer `steam_api64.dll` (exports). Initialiseert Steam alleen als de Steam-client al draait; start Steam nooit zelf. |
| `--vfs-exe <pad>` | Repack-exe met de vanilla-index (VFS-modus: vanilla wordt niet uitgepakt). |
| `--vfs-dll <pad>` | `ut2004vfs.dll` die in het game-proces geladen wordt (VFS-modus). |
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

## Steam-multiplayer (fase 6)

Via Steam (Spacewar, AppID 480) hosten en joinen zonder open poorten. In het hoofdmenu staan rechtsboven de knoppen
**Steam: Host**, **Steam: Lobbies** en **Uitnodigen**. De lobbybrowser toont host, map, speltype, spelers en versie.
Lobbies van een andere modversie staan er grijs in en zijn niet te joinen.

- De launcher draait een Steam-sidecar in zijn eigen proces. Het gameverkeer loopt via Steam Networking
  (unreliable, no-delay) naar een lokale UDP-relay op `127.0.0.1`. Protocol: [docs/sidecar-protocol.md](docs/sidecar-protocol.md).
- AppID 480 wordt alleen tijdens het initialiseren via de omgeving (`SteamAppId`) gezet. Er wordt geen `steam_appid.txt` naast de exe geschreven.
- Draait de Steam-client niet, dan start de launcher hem niet. De game toont dan "Steam niet actief"; LAN en internet werken gewoon.
- `steam_api64.dll` (Valve, gesigneerd) zit niet in git, maar wel in de release-zip (`launcher\steam_api64.dll`, zie `THIRD-PARTY-NOTICES.md`); de launcher laadt hem uit zijn eigen map. `tools\fetch-steam-api.ps1` haalt hem op uit de vastgepinde
  Steamworks.NET-release (SHA-256 en Authenticode gecontroleerd). `tools\publish.ps1` doet dat automatisch.
- Test-hulpmiddelen:
  - `UT2004ONLINE_STEAM_FAKE=1` geeft nep-Steam met demo-lobbies;
  - `tests\RelayHarness` verbindt twee echte game-instanties via een nep-Steamnetwerk.

## Spelersnaam

Draait Steam bij de eerste start en staat de naam in `User.ini` (`[DefaultPlayer] Name=`) nog op `Player` (of leeg), dan neemt de launcher de Steam-naam over
(alleen ASCII, max. 20 tekens, geen `? " % \ [ ] =` e.d.). Een naam die je zelf koos blijft altijd staan.

## VFS voor de repack (v0.3.0)

De privé-repack pakt vanilla niet meer uit. De `.bin`-delen bevatten de bestanden ruw (ongcomprimeerd);
`vfs\ut2004vfs.dll` (eigen code, x64) wordt door de launcher in het game-proces geladen (`--vfs-exe` +
`--vfs-dll`) en bedient via IAT-hooks in `UT2004.exe`, `Core.dll` en `Engine.dll` alle bestands-I/O
rechtstreeks uit de `.bins`. Mod-bestanden gaan vóór vanilla; writes en state gaan naar
`Documenten\My Games\Unreal Tournament 2004\`. De repack-stub pakt alleen de loader-subset
(`System\*.exe`, `System\*.dll`, `Default.ini`, `DefUser.ini`) uit naar `%TEMP%\UT2004-online`.

De game is OldUnreal 3374 (64-bit); de DLL wordt daarom als x64 gebouwd (`tools\build-vfs.ps1`).

## Release-indeling (v0.3.0)

Assets van een GitHub-release: `unreal-tournament-2004-online-<versie>.zip`, `UT2004Online.exe` (los, voor zelf-update van de launcher), `twofly.json` en `checksums.txt` (SHA-256 per asset, formaat `<hash>  <bestand>`).

De zip wordt uitgepakt in de **mod-map** (de map boven `launcher\`; in TwoFly-modus ook de spelmap):

```
launcher\steam_api64.dll      (Valve, onveranderd; bij een update tijdens gebruik: oude wordt .old, identieke wordt overgeslagen)
launcher\UT2004Online.exe     (entry in twofly.json; bij zelf-update wordt de lopende exe overgeslagen en via het losse asset vervangen)
vfs\ut2004vfs.dll             (VFS voor de repack: leest vanilla rechtstreeks uit de .bins; x64, eigen code)
System\UT2004Online.u         (UnrealScript-package met het versielabel in het hoofdmenu)
config\UT2004.ini.template, config\User.ini.template, config\README.md
twofly.json, README.md, LICENSE, THIRD-PARTY-NOTICES.md
```

De zip bevat nooit bestanden van de game of van OldUnreal. Het enige externe binaire bestand is Valve's `steam_api64.dll`.

### `twofly.json`: `requires_vanilla`

`files` zijn bestanden die in de spelmap moeten bestaan (pad met `/`). Bij `sha256` is de waarde per bestand een **lijst met geaccepteerde hashes** (een van de drie moet kloppen), omdat de exe per versie verschilt: retail 3186 (cd), Epic 3369 en OldUnreal 3374 RC3 64-bit. De mod is getest met 3374 (zie `config\README.md`).

| Hash (SHA-256 van `System\UT2004.exe`) | Versie |
|---|---|
| `d92e0ba9...075c` | retail 3186 |
| `df3dc8b4...cf9d` | Epic-patch 3369 |
| `5dc59475...6a5c` | OldUnreal 3374 RC3, 64-bit |
