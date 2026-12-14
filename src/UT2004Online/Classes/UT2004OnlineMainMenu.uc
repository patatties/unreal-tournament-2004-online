// ============================================================================
// UT2004OnlineMainMenu
//
// Hoofdmenu van de UT2004 Online-mod. Gedraagt zich exact als het
// widescreen-hoofdmenu van OldUnreal 3374 (GUI2K4.UT2K4MainMenuWS) en voegt
// alleen een klein versielabel rechtsonder toe (AGENTS.md 5.3).
//
// Fase 6: rechtsboven een Steam-paneel (UT2004OnlineSteamMenuPanel).
//
// Alleen client-side GUI: deze package hoort NIET in ServerPackages.
// ============================================================================
class UT2004OnlineMainMenu extends UT2K4MainMenuWS
	config(user);

// Optioneel: de launcher kan de getoonde versie overschrijven via de user-ini:
//   [UT2004Online.UT2004OnlineMainMenu]
//   VersionOverride=mod v0.1.0
// Leeg = de versie die bij het bouwen in de package is gezet.
var config string VersionOverride;

// Testhook: Steam-pagina direct openen (alleen voor screenshots zonder invoer).
var config bool AutoOpenSteamPage;

var automated GUILabel l_ModVersion;
// Steam: Host / Steam: Lobbies / Uitnodigen + status (fase 6).
var automated UT2004OnlineSteamMenuPanel p_Steam;

function InitComponent(GUIController MyController, GUIComponent MyOwner)
{
	Super.InitComponent(MyController, MyOwner);
	l_ModVersion.Caption = GetModVersionText();
	log("UT2004Online: hoofdmenu geladen," @ l_ModVersion.Caption, 'UT2004Online');
}

static function string GetModVersionText()
{
	if (default.VersionOverride != "")
		return default.VersionOverride;
	return class'UT2004OnlineVersion'.default.VersionText;
}

defaultproperties
{
	Begin Object Class=GUILabel Name=ModVersionLabel
		Caption="mod"
		TextAlign=TXTA_Right
		TextFont="UT2SmallFont"
		TextColor=(R=207,G=185,B=103,A=170)
		bTransparent=True
		ShadowColor=(A=170)
		ShadowOffsetX=1.000000
		ShadowOffsetY=1.000000
		WinLeft=0.600000
		WinTop=0.968000
		WinWidth=0.392000
		WinHeight=0.028000
		RenderWeight=0.900000
		bAcceptsInput=False
		bNeverFocus=True
		bScaleToParent=True
		bBoundToParent=True
	End Object
	l_ModVersion=GUILabel'ModVersionLabel'

	Begin Object Class=UT2004OnlineSteamMenuPanel Name=SteamPanel
		WinLeft=0.760000
		WinTop=0.012000
		WinWidth=0.230000
		WinHeight=0.190000
		RenderWeight=0.900000
		bBoundToParent=True
		bScaleToParent=True
	End Object
	p_Steam=UT2004OnlineSteamMenuPanel'SteamPanel'
}
