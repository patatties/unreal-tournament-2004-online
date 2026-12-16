# Steam-sidecar: protocol tussen game en launcher

De launcher (`UT2004Online.exe`) draait tijdens het spelen een kleine **Steam-sidecar** in zijn eigen proces.
De game praat ermee via een TCP-verbinding op `127.0.0.1`. Die verbinding loopt via `UT2004OnlineSteamLink`, een `TcpLink` in UnrealScript.
De sidecar regelt Steam (Spacewar, AppID 480): lobbies, uitnodigen, rich presence en het doorsturen van het gameverkeer (de relay).
De game zelf weet niets van Steam.

## Verbinden

- Bij het starten kiest de launcher een vrije poort op `127.0.0.1` en een willekeurig token van 128 bits (hex).
- Hij zet beide in de user-ini van de game:

  ```ini
  [UT2004Online.UT2004OnlineSteamLink]
  SidecarPort=51234
  SidecarToken=9f0c...e1
  ```

  Na afloop zet de launcher `SidecarPort=0` en een leeg token terug. Is de poort 0, dan is er geen sidecar: de game is niet via de launcher gestart, en de Steam-knoppen tonen "Steam niet actief".
- De sidecar luistert alleen op `127.0.0.1`. Er gaat dus niets het netwerk op en er komt geen firewall-melding.
- Er mogen maximaal 8 verbindingen tegelijk open zijn.
- De eerste regel van de game moet `HELLO <token> 1` zijn. Bij een verkeerd token antwoordt de sidecar `ERROR code=auth` en sluit hij de verbinding.

## Opdrachten van de launcher

De launcher kan al iets doen voordat de game draait (`+connect_lobby <id>` of `--host`). De game start dan gewoon, zonder URL op de opdrachtregel, en hoort het bij zijn eerste `HELLO`.
Na `WELCOME` en `STATUS` volgt dan meteen:

- `JOINED ...` als de lobby al gejoind is (`STATUS` zegt al `role=client`). De game verbindt zoals na een gewone `JOIN`. Dit komt één keer, ook bij een later nieuw level.
- `OPEN url=... name=...` bij `--host`. De game opent die URL als listen server en geeft hem deze naam (leeg = de naam uit de game). Met Steam bestaat de lobby dan al
  (`role=host`, `ready=0`); hij wordt `ready=1` bij de eerste `SERVER port=...`, net als bij `HOST`. Zonder Steam is `role=none` en draait de server alleen op het LAN.
- `ERROR code=start msg=...` als het niet lukte. De speler heeft dan ook al een melding van de launcher gezien.

Hetzelfde geldt voor een join-verzoek uit Steam dat binnenkomt als er even geen game-verbinding is (menu nog niet geladen, levelwissel).
Meldt de game zich niet binnen 3 minuten (bij `--host`: draait de server dan nog niet), dan verlaat de sidecar de lobby.

Waarom niet met `127.0.0.1:<poort>` als eerste game-argument: draait er al een UT2004-venster, dan stuurt de nieuwe game zijn opdrachtregel daarheen en
stopt hij zelf; met een URL zou de lopende game zijn potje verlaten. En zonder hoofdmenu is er geen `UT2004OnlineSteamInteraction`, dus geen uitnodigingen, `LEAVE` of `SERVER`.

## Regelformaat

- Eén bericht per regel, afgesloten met LF (CRLF wordt ook geaccepteerd). De tekenset is Latin-1. Een regel is maximaal 1000 tekens.
- Een regel bestaat uit: `VERB arg1 arg2 key=value key=value ...`
  - Het verb staat in hoofdletters.
  - Argumenten zonder `=` zijn positioneel.
  - Voor keys maakt hoofdletter of kleine letter niet uit.
- Escapen in waarden (en argumenten):
  - spatie, `%` en `=` worden altijd als `%XX` geschreven;
  - stuurtekens en tekens boven 0x7E ook als `%XX`;
  - tekens boven 0xFF worden `%uXXXX`.
- Booleans worden als `1` of `0` geschreven.
- Steam-id's en lobby-id's zijn 64-bit getallen. Ze worden als decimale tekst verstuurd; UnrealScript bewaart ze als string.
- Onbekende keys worden genegeerd. Zo kan het protocol groeien zonder dat oude clients breken.
- De protocolversie staat in `WELCOME version=`; nu is dat `1`.

## Commando's (game → sidecar)

| Commando | Betekenis | Antwoord |
|---|---|---|
| `HELLO <token> <versie>` | Aanmelden | `WELCOME`, daarna `STATUS` |
| `STATUS` | Huidige toestand opvragen | `STATUS` |
| `PING` | Levensteken | `PONG` |
| `HOST [friends] [max=<n>]` | Steam-lobby maken: openbaar, of `friends` = alleen vrienden | `HOSTING lobby=<id> ready=0` (ook naar andere verbindingen) |
| `SERVER port=<p> map=<m> gametype=<g> players=<n> maxplayers=<n> name=<s>` | Host meldt zijn listen server. Met `port>0` wordt de lobby `ready=1` en joinbaar. De game stuurt dit elke 5 s zolang hij host. | `OK cmd=SERVER` |
| `LIST [compatible]` | Lobbies opvragen. Er wordt altijd gefilterd op `game=unreal-tournament-2004`; met `compatible` ook op `proto` | `LOBBY ...` per lobby, daarna `LOBBYEND count=<n>` |
| `JOIN <lobby-id>` | Lobby joinen en de relay opzetten | `JOINING lobby=<id>`, daarna `JOINED ...` of `ERROR` |
| `INVITE [steamid]` | Zonder id: het uitnodigingsvenster van de Steam-overlay openen. Met id: die vriend direct uitnodigen | `OK cmd=INVITE overlay=<0/1>` of `OK cmd=INVITE friend=<naam>` |
| `FRIENDS` | Steam-vrienden opvragen | `FRIEND id= name= online=` per vriend, daarna `FRIENDEND count=<n>` |
| `LEAVE` | Lobby verlaten, relay stoppen | `LEFT`, daarna `STATUS` |

## Berichten (sidecar → game)

| Bericht | Velden |
|---|---|
| `WELCOME` | `version`, `steam` (1/0), `name` (Steam-naam), `proto` (bv. `1+3374`), `modver` |
| `STATUS` | `steam`, `name`, `reason` (waarom Steam niet actief is, bv. `Steam niet actief`), `lobby`, `role` (`none`/`host`/`client`), `members`, `relayport`, `ready`, `proto` |
| `HOSTING` | `lobby`, `ready` |
| `LOBBY` | `id`, `host`, `name`, `map`, `gametype`, `players`, `max`, `version` (modversie), `proto`, `ok` (1 = compatibel), `ready` (server draait), `members`, `mine` (eigen lobby) |
| `JOINED` | `port` (de game doet `open 127.0.0.1:<port>`), `lobby`, `host` |
| `OPEN` | `url`, `name`: listen server starten (launcher-optie `--host`), één keer |
| `INVITED` | `lobby`, `from`: er is een Steam-uitnodiging binnengekomen. De UI toont "Uitnodiging aannemen" |
| `MEMBER` | `name`, `joined` (1/0), `members` |
| `LOBBYCLOSED` | `reason`: de host is weg. De client verlaat de lobby |
| `ERROR` | `code`, `msg` (Nederlandse tekst om te tonen) |

Foutcodes:

| Code | Betekenis |
|---|---|
| `auth` | Verkeerd of ontbrekend token |
| `nosteam` | Steam is niet actief |
| `badarg` | Fout argument |
| `unknown` | Onbekend commando |
| `create` | Lobby maken mislukt |
| `self` | Je probeert je eigen lobby te joinen |
| `busy` | Er loopt al een join |
| `incompatible` | Andere modversie of ander protocol: **er wordt nooit gejoind** |
| `gone` | De lobby bestaat niet meer, of de host is intussen weg |
| `full` | De server is vol |
| `wronggame` | Geen lobby van deze game |
| `join` | Joinen mislukt: host nog niet klaar, of Steam weigert |
| `timeout` | Steam antwoordt niet (10 s per aanroep), of de game meldde zich niet op tijd |
| `start` | Een opdracht van de launcher is mislukt; `msg` zegt waarom |
| `nolobby` | Je zit niet in een lobby |
| `invite` | Uitnodigen mislukt |

Een `GameLobbyJoinRequested` uit Steam (vriendenlijst → "Join game") en `+connect_lobby <id>` uit rich presence lopen via dezelfde join-route als `JOIN`. De game krijgt dan gewoon `JOINING`/`JOINED`.

Elke join gaat in deze volgorde: lobbydata ophalen (`RequestLobbyData`), `game`, `proto`, `ready` en aantal spelers controleren, `JoinLobby`, en daarna
dezelfde controle nog eens. Een antwoord van Steam dat na de timeout komt, wordt teruggedraaid (lobby weer verlaten).

## Lobby-metadata (Steam)

AppID 480 wordt door veel games gedeeld. Daarom gebruiken we vaste keys en filtert de lijst daarop.

| Key | Voorbeeld | Doel |
|---|---|---|
| `game` | `unreal-tournament-2004` | Filter: alleen onze lobbies |
| `proto` | `1+3374` | `<MOD_PROTOCOL>+<engineversie>`. Moet gelijk zijn, anders: niet joinen |
| `modver` | `0.1.0` | Weergave in de lijst en in foutmeldingen |
| `host` | Steam-naam | Weergave |
| `name`, `map`, `gametype`, `players`, `maxplayers` | | Weergave, bijgewerkt via `SERVER` |
| `ready` | `1` | De listen server draait. Joinen kan pas als dit 1 is |

## Relay (gameverkeer)

- **Host:** de game draait een listen server op `127.0.0.1:<port>`.
  - Per Steam-peer opent de sidecar een eigen UDP-socket op `127.0.0.1:<willekeurig>`.
  - Voor de game ziet elke speler er dus uit als een apart adres.
  - Antwoorden van de game gaan via die socket terug naar de juiste peer.
  - Een peer die 60 s niets stuurt, wordt opgeruimd.
- **Client:** de sidecar opent een UDP-socket op `127.0.0.1:<clientpoort>` en meldt `JOINED port=<clientpoort>`. De game verbindt met `127.0.0.1:<clientpoort>`.
- **Transport:** Steam Networking Messages, kanaal 0, unreliable + no-delay. Steam regelt de NAT-traversal en de relay via Valve-servers.
- Alleen de gamepoort wordt doorgestuurd. Query- en beacon-poorten niet.
- Verkeer van andere Steam-gebruikers wordt alleen aangenomen van leden van de eigen lobby. Een client neemt alleen verkeer van de host aan.

## Testen zonder Steam

| Instelling | Effect |
|---|---|
| `UT2004ONLINE_STEAM=off` of `--no-steam` | Geen Steam. De sidecar draait wel en meldt `steam=0 reason=Steam niet actief (uitgezet)` |
| `UT2004ONLINE_STEAM_FAKE=1` | Nep-Steam met demo-lobbies, één daarvan met een andere versie (alleen voor tests en screenshots) |

`tests\RelayHarness --launcher-e2e` draait twee complete launchers op een nep-Steamnetwerk, elk met een echte game: de ene met `--host`, de andere met
`+connect_lobby <id>`.

`tests\RelayHarness` laat twee sidecars op een nep-Steamnetwerk met elkaar praten. Zo kunnen twee echte game-instanties via client-relay → nep-transport → host-relay met elkaar verbinden.

## Testen met echte Steam (alleen met akkoord van de accounteigenaar)

- `RelayHarness --live-lobby-test [--hold <s>] --dll-dir <map met steam_api64.dll>` test met één account:
  - lobby maken met metadata;
  - de lobby terugvinden met en zonder het proto-filter;
  - een lobby met een ander protocol: die is incompatibel en `JOIN` wordt geweigerd;
  - opruimen en `SteamAPI_Shutdown`.
- De test start Steam nooit zelf, stuurt geen uitnodigingen en opent de overlay niet.
- `UT2004ONLINE_STEAM_TRACE=1` logt elke Steam-callback en elk call-result met grootte en ruwe bytes. Callbacks die we lezen, worden vergeleken met de verwachte grootte uit SDK 1.65.
