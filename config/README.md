# config\ — ini-overrides (fase 1: resolutie en framerate)

Deze map bevat **alleen onze eigen sleutels**, geen kopie van de ini's van de game.
De ini's van UT2004 (ook die van de OldUnreal-patch 3374) zijn van de game zelf en horen niet in deze publieke repo.

| Bestand | Hoort bij | Basis |
|---|---|---|
| `UT2004.ini.template` | systeem-ini (`-ini=`) | `System\Default.ini` van de game (3374) |
| `User.ini.template` | gebruikers-ini (`-userini=`) | `System\DefUser.ini` van de game (3374) |

Alle sleutels zijn gecontroleerd tegen de 3374-binaries (`Engine.dll`, `WinDrv.dll`, `D3D11Drv.dll`) en de scriptbron in `Engine.u`/`GUI2K4.u`, en getest met de game (zie `work\notes\fase-1.md`, alleen lokaal).

## Waarom `.template` en niet `UT2004.ini`

De engine vult een ontbrekende of halve ini **niet** aan vanuit `Default.ini`. Alleen als het `-ini=`-bestand helemaal niet bestaat, maakt de engine het aan als kopie van `Default.ini`. Getest: een ini met alleen onze sleutels als `-ini=` geeft direct een *Critical Error*: `Can't find ini:Engine.Engine.GameEngine in configuration file`. Er ontbreken dan o.a. `[Core.System] Paths=` en `[Engine.Engine]`.

De launcher bouwt daarom de echte ini's zelf op (sinds fase 2, `src\Launcher\GameIni.cs`):

1. Bestaat `config\UT2004.ini` in My Games nog niet: kopie van `<game>\System\Default.ini`. Idem `config\User.ini` uit `DefUser.ini`.
2. De template wordt samengevoegd (syntax hieronder). **De eerste keer alles; daarna alleen de regels die in de template veranderd of nieuw zijn** sinds de vorige keer. Wat de speler zelf in het menu veranderde, blijft dus staan, behalve als een nieuwe mod-versie precies die sleutel in de template wijzigt.
   De laatst toegepaste template staat als kopie in My Games: `config\UT2004.ini.applied-template` en `config\User.ini.applied-template`. Weggooien = bij de volgende start de hele template opnieuw toepassen.
3. Sleutels die de launcher altijd zelf zet: de state-paden (zie "State in My Games"), het pad naar de mod-pakketten (`Paths=<mod>\System\*.u`, alleen als de mod los van de installatie staat) en het hoofdmenu met versielabel (`MainMenuClass` / `ForceMainMenuClass` = `UT2004Online.UT2004OnlineMainMenu`, alleen als `UT2004Online.u` in `<mod>\System\` of in de `System`-map van de game staat; anders terug naar `GUI2K4.UT2K4MainMenuWS`).
4. Alleen bij de eerste keer: `FullscreenViewportX/Y` = native resolutie van het primaire beeldscherm (de template zet 1920x1080 als terugval).

## Template-syntax

Per `[Sectie]` (hoofdletterongevoelig, zoals de engine):

| Regel | Betekenis |
|---|---|
| `Sleutel=Waarde` | Vervangen: alle bestaande regels met die sleutel worden één regel met deze waarde (aanmaken als hij ontbreekt). |
| `Sleutel=A` en `Sleutel=B` (dezelfde sleutel vaker in één sectie) | Lijst **vervangen**: de hele bestaande lijst (bv. alle `Paths=`) wordt precies deze lijst. |
| `+Sleutel=Waarde` | **Toevoegen** aan een lijst (`Paths=`, `EditPackages=`, `ServerPackages=`, `ServerActors=`, `Suppress=` ...), alleen als die waarde er nog niet in staat. De rest van de lijst blijft. |
| `-Sleutel=Waarde` | Die waarde uit de lijst halen. |
| `!Sleutel` | Alle regels met die sleutel weghalen. |
| `; ...` | Commentaar; lege regels worden overgeslagen. |

Gebruik voor lijsten bijna altijd `+`: zo blijven nieuwe pakketten van de game of van andere mods staan. Een gewone `Sleutel=` op een lijst-sleutel vervangt de hele lijst door één regel.

## State in My Games (fase 2)

Alles komt in `Documenten\My Games\Unreal Tournament 2004\` (bepaald met `SHGetKnownFolderPath`). Getest met 3374 (64-bit, D3D11):

| Wat | Waar | Hoe |
|---|---|---|
| Systeem-/gebruikers-ini | `config\UT2004.ini`, `config\User.ini` | `-ini=`, `-userini=` |
| Game-log | `logs\UT2004.log` | `-abslog=` |
| Launcher-log | `logs\launcher.log` | launcher |
| Screenshots | `screenshots\Shot00000.png` ... | `[Screenshots] ShotMask` in `User.ini` met een relatief pad. 3374 leest **geen** `ShotDir` (staat wel in `DefUser.ini`, maar in geen enkele binary); het plakt `ShotMask` achter `..\ScreenShots\`. Werkt alleen als My Games op dezelfde schijf staat als de game. |
| Gedownloade pakketten (`.uxx`) | `cache\packages\` | `[Core.System] CachePath` (absoluut pad met spaties werkt) |
| Savegames (`.usa`) | `saves\` | `[Core.System] SavePath` |
| Launcher-cache, updates | `cache\` | launcher |

Paden met spaties op de opdrachtregel: 3374 bouwt zijn commandoregel opnieuw op uit argv en leest `-userini=` en `-abslog=` maar tot de eerste spatie (ook met aanhalingstekens). De launcher geeft daarom korte 8.3-paden mee (`C:\Users\x\DOCUME~1\MYGAME~1\UNREAL~1\config\User.ini`). `-ini=` kan ook met `"-ini=\"pad met spaties\""`.

**Blijft nog in de installatiemap** (vaste paden in de engine, geen ini-sleutel of optie):

- `Demos\*.demo4` (`..\Demos` vast in `Engine.dll`; ook het demo-menu kijkt alleen daar);
- een lege map `ScreenShots\` (de engine maakt hem altijd aan);
- `Saves\*.uvx` (singleplayer-profielen; `..\Saves` vast in `Engine.dll`, niet getest);
- `UserLogs\` (alleen met lokale stat-logging), `Benchmark\` (alleen bij benchmarks);
- `System\Running.ini` (leeg, alleen zolang de game draait; blijft staan na een crash) en `System\minidump-v3374.dmp` (alleen bij een crash);
- `System\UPlaylists.ini` (muziek-playlists; de game maakt hem aan als hij ontbreekt);
- `System\*.ucl` (cache-records; niet gezien met `UT2004Online.u` uit de modmap).

Dit vraagt later een redirect-hook of VFS-laag.

## UT2004.ini.template

| Sectie | Sleutel | Waarde | Waarom |
|---|---|---|---|
| `[Engine.Engine]` | `RenderDevice` | `D3D11Drv.D3D11RenderDevice` | De Direct3D 11-renderer van 3374. Standaard staat 3374 nog op D3D9. Getest in vensters van 1280x720 t/m 1920x1080, 1720x720 (21:9) en 1920x540 (32:9). |
| `[Engine.GameEngine]` | `MainMenuClass` | `GUI2K4.UT2K4MainMenuWS` | Het widescreen-hoofdmenu van 3374 (ook de 3374-standaard; hier vastgezet). Past zich aan 16:9, 21:9 en 32:9 aan. |
| `[WinDrv.WindowsClient]` | `MaxMenuFrameRate` | `144` | FPS-limiet in het menu. Meer is zinloos en maakt de GPU warm. |
| | `MaxOfflineFrameRate` | `240` | FPS-limiet in offline spel (botmatch, singleplayer). `0` = geen limiet (getest: 600-1000 FPS). De spelsnelheid hangt niet van de FPS af (gemeten bij 60, 144 en ongecapt). |
| | `MaxOnlineFrameRate` | `250` | FPS-limiet online (3374-standaard). Hoger heeft online geen voordeel en oude servers verwachten dit niet. |
| | `FullscreenViewportX/Y` | `1920` / `1080` | Resolutie bij volledig scherm. De launcher hoort hier de native resolutie in te zetten. |
| | `WindowedViewportX/Y` | `1600` / `900` | Venstergrootte in windowed modus (16:9). |
| `[D3D11Drv.D3D11RenderDevice]` | `ScalingMode` | `AspectRatio` | Waarden (uit `D3D11Drv.dll`): `Stretch` of `AspectRatio`. Bepaalt hoe het beeld op het scherm wordt geschaald als de renderresolutie niet gelijk is aan de uitvoer (volledig scherm met een andere resolutie dan de desktop). `AspectRatio` = zwarte balken in plaats van uitrekken. In windowed modus heeft het geen effect: getest met `Stretch` en `AspectRatio`, bij het vergroten van het venster doet de renderer een nieuwe `SetRes` op de nieuwe venstergrootte. |
| | `UseVSync` | `False` | Geen VSync; de FPS-limiet hierboven regelt het tempo. Zet op `True` tegen tearing. |
| | `DesiredRefreshRate` | `0` | `0` = verversingsfrequentie van de desktop houden. |
| | `UseShaderCache` | `False` | Fase 2: anders schrijft D3D11Drv `D3DShaderCache.dat` naast de exe (er is geen sleutel voor een ander pad). Zonder cache worden de 82 shaders bij het starten gecompileerd; gemeten opstarttijd 0,38 s i.p.v. 0,40 s, geen merkbaar verschil. |
| `[IpDrv.TcpNetDriver]` | `MaxClientRate` | `100000` | Max. netspeed die een (LAN-)client van onze server krijgt. |
| | `MaxInternetClientRate` | `100000` | Idem voor internetclients. |

## User.ini.template

| Sectie | Sleutel | Waarde | Waarom |
|---|---|---|---|
| `[Engine.PlayerController]` | `HorizPlusFOVScale` | `1.000000` | Hor+ FOV (3374). `1` = aan: de FOV-waarde geldt voor 4:3 en het beeld wordt breder bij een breder scherm (90 graden bij 4:3 wordt ca. 106 graden bij 16:9, 122 bij 21:9 (3440x1440), 139 bij 32:9 (5120x1440)). `0` = oud gedrag (horizontaal altijd 90 graden; bij breedbeeld valt er boven en onder beeld weg, getest op 32:9). In het menu is dit het 3374-vinkje "Hor+ FOV". Tip voor 32:9: 139 graden geeft duidelijke vervorming aan de randen; een `DesiredFOV` van 75-80 (ca. 125-130 graden) speelt rustiger. |
| | `DesiredFOV` / `DefaultFOV` | `90` | FOV bij 4:3 (met Hor+). |
| | `bDynamicNetSpeed` | `True` | Engine verlaagt de netspeed zelf bij pakketverlies. |
| `[Engine.Player]` | `ConfiguredInternetSpeed` | `50000` | Netspeed online. Minimaal 15000 gevraagd; 50000 is een keuze uit het 3374-menu en past bij moderne verbindingen. De server begrenst dit met zijn eigen `MaxInternetClientRate`. |
| | `ConfiguredLanSpeed` | `100000` | Netspeed op LAN. |
| `[GUI2K4.UT2k4MainMenuWS]` | `ForceMainMenuClass` | `GUI2K4.UT2K4MainMenuWS` | Zorgt dat 3374 het widescreen-menu blijft gebruiken (3374 zet het hoofdmenu hiermee terug als een mod het verandert). |

## Overige afspraken voor de launcher (uit de fase-1-tests, sinds fase 2 ingebouwd)

- **Log:** gebruik `-abslog=<pad>` in plaats van `-log=<pad>`. Met `-log=` opent de game een extra logvenster ("Unreal Tournament 2004 (Starting)"); met `-abslog=` niet. Beide schrijven naar het opgegeven absolute pad.
- **DPI:** `UT2004.exe` (3374) is niet DPI-aware: geen `dpiAware` in het ingebedde manifest en geen DPI-API-aanroepen. Een extern manifest naast de exe wordt genegeerd (er is al een ingebed manifest). Werkt wel, zonder register: de launcher zet voor het child-proces de omgevingsvariabele `__COMPAT_LAYER=HighDpiAware` (bestaande waarde aanvullen, niet overschrijven). Gemeten: het proces wordt dan *Per-Monitor DPI aware* (niet V2).
- **Venster groter dan het scherm:** Windows begrenst een venster tot het scherm. Een windowed resolutie groter dan de monitor (bv. 3840x2160 op een 1080p-scherm) wordt dus in de praktijk de schermgrootte. Voor 4K/ultrawide: volledig scherm gebruiken met `FullscreenViewportX/Y` = native resolutie.

## Niet hier (bewust)

- `StartupFullscreen`: de keuze windowed/volledig scherm laten we aan de speler en het menu (wordt onthouden in de ini). De launcher zet `-windowed` alleen in testmodus.
- `CaptureMouse=False`: alleen voor tests. Voor gewoon spelen moet de muis wel gevangen worden.
- HUD-schaal (`[Engine.HUD] HudScale`, `HudCanvasScale`): standaard 1.0 bleef in alle geteste resoluties leesbaar.

## Master servers en LAN (fase 6a)

`[IpDrv.MasterServerLink]` in `UT2004.ini.template`:

| Sleutel | Waarde | Waarom |
|---|---|---|
| `MasterServerList` (5x) | `ut2004master.333networks.com`, `ut2004master.errorist.eu`, `ut2004master.gonespy.com`, `master.frag-net.com`, `master.noccer.de`, alle `Port=28902,Group=1` | De master servers van Epic zijn sinds 24-01-2023 offline; dit zijn de community-masters. Een herhaalde sleutel vervangt de hele lijst (zie template-syntax). |
| `LANPort` / `LANServerPort` | `11777` / `10777` | Vanilla-waarden, hier vastgezet. LAN-zoekopdrachten gaan als UDP-broadcast naar 10777; antwoorden komen terug op 11777. |

- **`Group`:** per groep spreekt de game **één willekeurige** master aan (loadbalancing en uitwijken als er één weg is); `Group=0` betekent "altijd aanspreken". Alle vijf in groep 1 komt overeen met de 3374-standaard. Alle servers staan op alle masters (333networks synchroniseert), dus één master is genoeg voor een volledige lijst.
- **Niet opgenomen:** `utmaster.openspy.net` (in 3374 `Default.ini` als `Group=2`): de DNS-naam bestaat niet meer (gemeten 14-12-2026, ook via 1.1.1.1), het zou elke keer een time-out geven.
- Gemeten op 14-12-2026: alle vijf bereikbaar (DNS + TCP 28902), alle vijf leveren de serverlijst (547-627 servers, `RI_Success`) en de MOTD. Zie `work\notes\fase-6-lan.md` (alleen lokaal).
- **CD-key:** de master servers vragen een challenge; met de automatische key van 3374 (zie `vragen-voor-peter.md`) wordt de client geaccepteerd (geen `RI_AuthenticationFailed`/`RI_BadClient`), de Internet-tab van de browser gaat open en de lijst komt binnen.
- **LAN:** werkt zonder Steam en zonder master server (broadcast, UDP 10777/11777, spelpoort 7777, query-poort 7778). Twee instanties op één pc delen die vaste poorten; zie de notities voor de gevolgen.

## Netsnelheid (zie ook fase 1)

| Bestand | Sleutel | Waarde | Waarom |
|---|---|---|---|
| `UT2004.ini.template` | `[IpDrv.TcpNetDriver] MaxClientRate` / `MaxInternetClientRate` | `100000` / `100000` | Serverkant: maximale bytes/s per client (Default.ini 100000, vanilla 10000-25000 is te krap). |
| `User.ini.template` | `[Engine.Player] ConfiguredInternetSpeed` / `ConfiguredLanSpeed` | `50000` / `100000` | Clientkant. De vanilla-standaard 9636 is een inbelverbinding en laat de browser vragen of je je netsnelheid wilt instellen. |
| | `[Engine.PlayerController] bDynamicNetSpeed` | `True` | De client past zijn snelheid aan bij de verbinding. |

De tickrates van de server (`NetServerMaxTickRate=20`, `LanServerMaxTickRate=35`) zijn de 3374-standaard en blijven ongemoeid.
