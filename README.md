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
| `+connect_lobby <id>` | Join deze Steam-lobby (ook `--connect-lobby <id>`). Zie "Direct een lobby in". |
| `--host` | Host meteen een server met een Steam-lobby. Opties: `--map`, `--gametype`, `--max-players`, `--name`, `--friends-only`. Zie "Direct hosten". |
| `--test` | Windowed, `-nosound`, game start geminimaliseerd zonder focus te stelen. |
| `--windowed` | Start in een venster. |
| `--dry-run` | Toon de commandoregel en stop zonder de game te starten. |
| `--no-steam` | Geen Steam (ook via `UT2004ONLINE_STEAM=off`). LAN en internet werken gewoon. |
| `--steam-check` | Controleer `steam_api64.dll` (exports). Initialiseert Steam alleen als de Steam-client al draait; start Steam nooit zelf. |
| `--vfs-exe <pad>` | Repack-exe met de vanilla-index (VFS-modus: vanilla wordt niet uitgepakt). |
| `--vfs-dll <pad>` | `ut2004vfs.dll` die in het game-proces geladen wordt (VFS-modus). |
| `--version` | Toon het versienummer (`vX.Y.Z-dev+hash` bij niet-release builds). |

De launcher is een venster-programma: er opent nooit een console- of Terminalvenster. Tekstuitvoer (`--version`, `--help`, `--dry-run`,
`--steam-check`, `--test`) komt in de console waaruit je hem start, of in de pijp of het bestand waarnaar je hem omleidt. Een shell wacht niet op een
venster-programma; wil je dat wel, gebruik dan `start /wait` (cmd) of `| Out-Host` (PowerShell).

Fouten verschijnen in een meldingvenster en in `logs\launcher.log`. Er komt geen venster bij `--test`, `--dry-run`, omgeleide uitvoer of
`UT2004ONLINE_NO_DIALOGS=1`. Exitcodes: `0` goed, `1` onverwachte fout, `2` game niet gevonden, `3` game start niet, `4` UT2004 draait al (bij `+connect_lobby` of `--host`); anders de exitcode van de game.

De game krijgt `-ini=`, `-userini=` en `-log=` naar de state-map. Bij de eerste start worden `UT2004.ini` en `User.ini` uit
`<mod>\config\` gekopieerd (als ze bestaan). Argumenten na `--` gaan ongewijzigd naar de game.

Updates: bij het starten wordt de laatste release opgevraagd: eerst bij de ondertekende updatelijst op Cloudflare (`UpdateList.cs`), dan bij GitHub (samen hooguit ongeveer 9 s wachten op stille of trage servers). Is die nieuwer, dan worden `unreal-tournament-2004-online-<versie>.zip`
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

### Direct een lobby in: `+connect_lobby <id>`

`UT2004Online.exe +connect_lobby 109775240000000001`. Het nummer is de Steam-lobby-id (decimaal, 64 bits). Steam moet al draaien.

1. De launcher haalt de lobbydata op en controleert `game`, `proto`, `ready` en of er plek is.
2. Hij joint de lobby en zet de relay klaar, en start dan pas de game.
3. Zodra het hoofdmenu geladen is, verbindt de game vanzelf met de host.

Lukt het niet (andere versie, lobby weg, server vol of nog niet klaar, andere game, geen Steam, Steam antwoordt niet), dan volgt een melding met de reden.
De game start daarna in het hoofdmenu, zonder te joinen. De melding sluit na 30 s vanzelf. Draait UT2004 al, dan start er geen tweede game (exitcode `4`).

Bij een zelf-update gaat de opdracht gewoon mee naar de nieuwe launcher. Steam kan de launcher niet zelf met `+connect_lobby` starten: AppID 480 is
Spacewar. "Join game" in de vriendenlijst werkt dus als de game al draait, en anders via TwoFly of deze opdrachtregel.

### LAN via TwoFly (v0.3.6)

`UT2004Online.exe --no-steam -- DM-Rankin?Game=XGame.xDeathMatch?MaxPlayers=8?Listen?LAN?MinPlayers=4?TimeLimit=15?GoalScore=25`

De kaart-URL komt vooraan in de opdracht aan de game. `--no-steam` met `?Listen?LAN` gebruikt een aparte
`UT2004.lan.ini` zonder openbare serverlijst, statistieken of webbeheer. `?TwoFlyParty` laat alleen voor deze
start ook het opgeslagen spelwachtwoord weg. Bij een schrijffout start de server niet. `MinPlayers` vult met
bots tot dit aantal spelers inclusief mensen. `Difficulty` (0–7), `WeaponStay`, `BalanceTeams` en
`FriendlyFireScale` (0–1) gaan rechtstreeks naar de bijpassende spelmodus. Het gewone Steam-menu blijft apart.

### Direct hosten: `--host`

`UT2004Online.exe --host --map CTF-FaceClassic --max-players 8 --name "Vrijdagavond" --friends-only`

| Optie | Betekenis |
|---|---|
| `--map <naam>` | Map uit `Maps\` (met of zonder `.ut2`). Standaard `DM-Rankin`, of een map die bij `--gametype` hoort. |
| `--gametype <type>` | `DM`, `TDM`, `CTF`, `ICTF`, `ONS`, `AS`, `BR`, `DOM`, `VCTF`, `MUT`, `LMS`, `INV`, de volle naam (`DeathMatch`) of `Pakket.Klasse`. Standaard wat bij de map hoort (`CTF-...` = Capture the Flag), anders DeathMatch. |
| `--max-players <n>` | 2 t/m 32, standaard 8. |
| `--name <naam>` | Servernaam, 1 t/m 40 tekens, zonder `"` en `\`. Standaard de naam uit de game. Geldt alleen voor deze server. |
| `--friends-only` | Lobby alleen voor je Steam-vrienden. |

- De launcher maakt de lobby voordat de game start. Joinen kan pas als de server echt draait (`ready=1`). Sluit je de game of ga je terug naar het hoofdmenu, dan is de lobby weg.
- Zonder Steam, of als Steam geen lobby maakt, start een gewone LAN-server. Een melding zegt dat.
- Klopt een optie niet of bestaat de map niet, dan volgt een melding en start de game in het hoofdmenu.
- `--host` samen met `+connect_lobby` kan niet; ook dan volgt een melding en het hoofdmenu.
- Bij `--host` en `+connect_lobby` slaat de launcher de intro over, alleen voor die start.

## Spelersnaam

Draait Steam bij de eerste start en staat de naam in `User.ini` (`[DefaultPlayer] Name=`) nog op `Player` (of leeg), dan neemt de launcher de Steam-naam over
(alleen ASCII, max. 20 tekens, geen `? " % \ [ ] =` e.d.). Een naam die je zelf koos blijft altijd staan.

## v0.3.4: ondertekend

Onze eigen programma's zijn ondertekend (`tools\make-release.ps1` doet dat vóór het inpakken en stopt zonder geldige handtekening). Achter of in een ondertekende exe mag niets meer geschreven worden. De exe van de repack is daarom het release-asset `ut2004-repack-stub-<versie>.exe`, byte voor byte; het mod-deel staat in `Unreal Tournament 2004.dat` ernaast. Een update vervangt beide samen.

Zet een release direct na `gh release create`, nooit ervoor, ook op de updatelijst: `python C:\DEV\GamesDev\_tools\r2\updates.py publish unreal-tournament-2004-online`.

Een bestaande kopie krijgt die vorm vanzelf. De updater van v0.3.2 en v0.3.3 zet alles nog in de exe, en 0.3.3 verandert daarbij de versie van de stub. De eerste start daarna zet de uitgebrachte stub terug (die staat nog in de downloadmap van de update, dus zonder internet) en verplaatst de rest naar de `.dat`. Kan dat niet, bijvoorbeeld in een alleen-lezen map, dan start de game vanuit de exe zoals hij is.

## v0.3.3: repack-stub als release-asset

De privé-repack krijgt zijn stub nu als apart release-asset (`ut2004-repack-stub-<versie>.exe`, met icoon en juiste `FileVersion`/`ProductVersion`). De stub controleert dat asset (MZ + PE, x64, geen volledige repack) voordat hij hem inzet en werkt bij een mod-only update de PE-versie van de eigen stub bij naar de nieuwe modversie. De vanilla-`.bins` blijven onaangeroerd.

## v0.3.2: kaartcontrole onder VFS

In de VFS-repack staan de vanilla-maps in de `.bins` en niet op schijf. De launcher las bij `--host --map <naam>` en bij de intro-skip (`NoIntro`) `..\Maps\<naam>.ut2` op schijf, vond niets en weigerde elke geldige map ("de map DM-Rankin staat niet in deze UT2004-installatie"), waarna de game in het hoofdmenu startte. De launcher leest nu de mapnamen uit de vanilla-index van `.bin` deel 0 (`src/Launcher/VfsIndex.cs`) en controleert daartegen; zonder VFS blijft de bestaande schijfcontrole gelden.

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
