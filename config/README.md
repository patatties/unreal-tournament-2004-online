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

De launcher (`fase-4`) kopieert nu `<mod>\config\UT2004.ini` en `User.ini` letterlijk naar `My Games\Unreal Tournament 2004\config\`. Daarom heten deze bestanden bewust `*.ini.template`: de huidige launcher pikt ze niet op en de game maakt bij de eerste start zelf een volledige ini.

**Wat de launcher moet doen (aanpassing voor fase 4):**

1. Bestaat `config\UT2004.ini` in My Games nog niet: kopieer `<game>\System\Default.ini` daarheen.
   Bestaat `config\User.ini` nog niet: kopieer `<game>\System\DefUser.ini` daarheen.
2. Voeg daarna elke sleutel uit `UT2004.ini.template` / `User.ini.template` samen: per `[sectie]` de regel `Sleutel=waarde` vervangen als hij bestaat, anders toevoegen aan die sectie (en de sectie aanmaken als hij ontbreekt). Commentaar (`;`) en lege regels overslaan.
3. Alleen bij de eerste keer (of bij een nieuwe template-versie) samenvoegen, zodat wat de speler in het menu verandert bewaard blijft.
4. Vul bij de eerste keer `FullscreenViewportX/Y` met de native resolutie van het beeldscherm (de template zet 1920x1080 als veilige standaard).

Let op: sleutels in een ini zijn uniek per sectie, behalve lijsten (zoals `Paths=`, `EditPackages=`, `ServerActors=`). Daar zitten er in deze templates geen van.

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

## Overige afspraken voor de launcher (uit de fase-1-tests)

- **Log:** gebruik `-abslog=<pad>` in plaats van `-log=<pad>`. Met `-log=` opent de game een extra logvenster ("Unreal Tournament 2004 (Starting)"); met `-abslog=` niet. Beide schrijven naar het opgegeven absolute pad.
- **DPI:** `UT2004.exe` (3374) is niet DPI-aware: geen `dpiAware` in het ingebedde manifest en geen DPI-API-aanroepen. Een extern manifest naast de exe wordt genegeerd (er is al een ingebed manifest). Werkt wel, zonder register: de launcher zet voor het child-proces de omgevingsvariabele `__COMPAT_LAYER=HighDpiAware` (bestaande waarde aanvullen, niet overschrijven). Gemeten: het proces wordt dan *Per-Monitor DPI aware* (niet V2).
- **Venster groter dan het scherm:** Windows begrenst een venster tot het scherm. Een windowed resolutie groter dan de monitor (bv. 3840x2160 op een 1080p-scherm) wordt dus in de praktijk de schermgrootte. Voor 4K/ultrawide: volledig scherm gebruiken met `FullscreenViewportX/Y` = native resolutie.

## Niet hier (bewust)

- `StartupFullscreen`: de keuze windowed/volledig scherm laten we aan de speler en het menu (wordt onthouden in de ini). De launcher zet `-windowed` alleen in testmodus.
- `CaptureMouse=False`: alleen voor tests. Voor gewoon spelen moet de muis wel gevangen worden.
- HUD-schaal (`[Engine.HUD] HudScale`, `HudCanvasScale`): standaard 1.0 bleef in alle geteste resoluties leesbaar.
