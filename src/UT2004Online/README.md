# UT2004Online (UnrealScript-package)

Client-side GUI-package van de UT2004 Online-mod. Hij bevat twee dingen:

- een hoofdmenu dat klein het modversienummer toont, rechtsonder in de stijl van het
  originele menu (bv. `mod v0.1.0-dev+d64b56a`);
- de Steam-UI (fase 6). Die praat met de Steam-sidecar van de launcher; zie `docs/sidecar-protocol.md`.

## Klassen

| Klasse | Wat |
|---|---|
| `UT2004OnlineMainMenu` | Subklasse van `GUI2K4.UT2K4MainMenuWS` (het widescreen-hoofdmenu van OldUnreal 3374). Identiek gedrag, plus een `GUILabel` rechtsonder (`UT2SmallFont`, goudkleurig, half transparant). |
| `UT2004OnlineSteamMenuPanel` | Paneel rechtsboven in het hoofdmenu: status plus de knoppen "Steam: Host", "Steam: Lobbies" en "Uitnodigen" (stijl `FooterButton`). Zonder Steam zijn de knoppen uitgeschakeld en staat er "Steam niet actief". |
| `UT2004OnlineSteamPage` | Lobbybrowser (`LargeWindow`) met de knoppen Vernieuwen, Join, Host (openbaar/vrienden), Verlaten, een vriendenlijst met Uitnodigen, en de knop "Uitnodiging aannemen". |
| `UT2004OnlineLobbyList` | `GUIMultiColumnList` met de kolommen Host, Map, Speltype, Spelers en Versie. Een andere versie staat er grijs in met "(andere versie)". |
| `UT2004OnlineSteamInteraction` | Lokale `Interaction` die levelwissels overleeft. Houdt de Steam-toestand bij, start de verbinding en reist bij `JOINED` naar `127.0.0.1:<relaypoort>`. Een host meldt zijn listen server elke 5 s (`SERVER`). |
| `UT2004OnlineSteamLink` | `TcpLink` naar de sidecar op `127.0.0.1` (`SidecarPort`/`SidecarToken` in de user-ini, gezet door de launcher). |
| `UT2004OnlineVersion` | Bevat de versietekst. De ingecheckte waarde (`mod v0.1.0-dev`) is alleen een terugval; `tools\build-uscript.ps1` zet bij het bouwen de echte versie. |

Vereist OldUnreal-patch 3374 (daar zit `UT2K4MainMenuWS` in).

## Bouwen

```powershell
.\tools\build-uscript.ps1 -GameDir <UT2004-install> -OutDir <uitvoermap> [-StageDir <bouwmap>] [-Version 0.1.0]
```

- De install wordt niet aangepast: `System\` wordt gekopieerd naar de bouwmap, daar komt een
  eigen `build.ini` (Paths naar de content van de install, `EditPackages=UT2004Online` erbij).
- Versie: staat er exact een tag `vX.Y.Z` op HEAD, dan `mod vX.Y.Z`; anders
  `mod v<Version>-dev+<korte hash>`. `<Version>` komt uit `twofly.json` (repo-root) of is `0.1.0`.
- Resultaat: `<OutDir>\UT2004Online.u`, `UT2004Online.version.txt` en `ucc-make.log`.
  Gebouwde `.u`-bestanden worden nooit gecommit.

## Activeren

`UT2004Online.u` in `System\` (of een map in `[Core.System] Paths`) en in de game-ini (bv. `UT2004.ini`):

```ini
[Engine.GameEngine]
MainMenuClass=UT2004Online.UT2004OnlineMainMenu
```

En in de user-ini (`User.ini`), anders vraagt het tabblad *Settings > Display* van 3374 of je
terug wilt naar het standaard widescreen-menu:

```ini
[GUI2K4.UT2K4MainMenuWS]
ForceMainMenuClass=UT2004Online.UT2004OnlineMainMenu
```

Terugdraaien: `MainMenuClass=GUI2K4.UT2K4MainMenuWS` (en `ForceMainMenuClass` idem).

### Versie overschrijven (optioneel)

De launcher kan de getoonde tekst overschrijven via de user-ini:

```ini
[UT2004Online.UT2004OnlineMainMenu]
VersionOverride=mod v0.1.0
```

Leeg of afwezig = de versie uit de build. Het bestand `cache\modversion.txt` van de launcher wordt
niet gelezen: UnrealScript kan geen willekeurige tekstbestanden lezen, de ini is de nette weg.

### Testhook

`[UT2004Online.UT2004OnlineMainMenu] AutoOpenSteamPage=True` opent de Steam-pagina direct na het hoofdmenu. Dit is alleen voor
screenshots in geautomatiseerde tests, zonder invoer. Standaard staat de hook uit.

## Netwerkveiligheid

- Deze package is **alleen client-side GUI**. Voeg hem **nooit** toe aan
  `[Engine.GameEngine] ServerPackages`: dan zouden servers hem naar clients sturen en
  clients zonder de mod niet meer kunnen joinen.
- Menu's worden niet gerepliceerd; spelen op servers zonder deze mod werkt gewoon.
  Er zijn geen gameplay-klassen, mutators of replicatie in deze package.
- De Steam-UI praat alleen met `127.0.0.1` (de sidecar). Het gameverkeer via Steam is gewone UT2004-netcode
  over een lokale UDP-relay; de server ziet een gewone client.
