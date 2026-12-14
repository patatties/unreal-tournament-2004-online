# UT2004Online (UnrealScript-package)

Client-side GUI-package van de UT2004 Online-mod. Op dit moment bevat hij één ding:
een hoofdmenu dat klein het modversienummer toont, rechtsonder in de stijl van het
originele menu (bv. `mod v0.1.0-dev+d64b56a`).

## Klassen

| Klasse | Wat |
|---|---|
| `UT2004OnlineMainMenu` | Subklasse van `GUI2K4.UT2K4MainMenuWS` (het widescreen-hoofdmenu van OldUnreal 3374). Identiek gedrag, plus een `GUILabel` rechtsonder (`UT2SmallFont`, goudkleurig, half transparant). |
| `UT2004OnlineVersion` | Bevat de versietekst. De ingecheckte waarde (`mod v0.0.0-dev`) is alleen een terugval; `tools\build-uscript.ps1` zet bij het bouwen de echte versie. |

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

## Netwerkveiligheid

- Deze package is **alleen client-side GUI**. Voeg hem **nooit** toe aan
  `[Engine.GameEngine] ServerPackages`: dan zouden servers hem naar clients sturen en
  clients zonder de mod niet meer kunnen joinen.
- Menu's worden niet gerepliceerd; spelen op servers zonder deze mod werkt gewoon.
  Er zijn geen gameplay-klassen, mutators of replicatie in deze package.
