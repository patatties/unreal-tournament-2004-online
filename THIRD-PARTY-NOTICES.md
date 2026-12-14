# Third-party notices

Deze mod bevat, naast eigen code (MIT, zie `LICENSE`), een extern onderdeel dat meegeleverd wordt.

## Steamworks redistributable: `launcher\steam_api64.dll`

- **Eigenaar:** Valve Corporation. Het bestand is door Valve digitaal ondertekend (Authenticode, Valve Corp.).
- **Wat:** het herdistribueerbare Steamworks-runtimebestand `steam_api64.dll` (Steamworks SDK 1.65), onveranderd.
- **Waarvoor:** de Steam-sidecar van de launcher (lobbies, uitnodigingen en peer-to-peer-verbinding via Steam Networking).
  Zonder Steam of zonder dit bestand werken LAN en internet-spelen gewoon; alleen de Steam-knoppen zijn dan niet beschikbaar.
- **Licentie:** Valve staat toe dat de Steamworks-redistributable meegeleverd wordt met een toepassing die hem gebruikt
  (Steamworks SDK Access Agreement). Alle rechten op dit bestand blijven bij Valve.
- **SHA-256:** `e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d`
- **Herkomst:** het bestand komt uit de release 2025.165.0 van Steamworks.NET (`Steamworks.NET-Standalone_2025.165.0.zip`,
  `Windows-x64/steam_api64.dll`), via `tools/fetch-steam-api.ps1`, dat zowel de zip als het bestand tegen een vaste SHA-256 controleert.
  Het bestand staat niet in de git-repository; alleen in de release-zip.

## Steamworks.NET (bron van de download)

- **Project:** https://github.com/rlabrecque/Steamworks.NET (Riley Labrecque)
- **Licentie:** MIT
- Alleen de verpakking van Valve's `steam_api64.dll` wordt daaruit gehaald; de launcher bevat zelf geen Steamworks.NET-code.

```
The MIT License (MIT)

Copyright (c) 2013-2025 Riley Labrecque

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```
