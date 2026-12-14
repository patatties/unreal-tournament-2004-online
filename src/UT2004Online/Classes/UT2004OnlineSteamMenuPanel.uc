// ============================================================================
// UT2004OnlineSteamMenuPanel
//
// Klein paneel rechtsboven in het hoofdmenu: Steam: Host, Steam: Lobbies,
// Uitnodigen en een statusregel. In de stijl van de UT2K4-footerknoppen.
// (Een paneel en geen losse knoppen in het menu zelf: het hoofdmenu tekent bij
// elke gefocuste GUIButton in zijn eigen Controls een highlight vanaf links.)
// Zonder Steam: knoppen uit, tekst "Steam niet actief"; LAN/internet werken
// gewoon via de originele knoppen.
// ============================================================================
class UT2004OnlineSteamMenuPanel extends GUIPanel;

var automated GUILabel  l_Status;
var automated GUIButton b_SteamHost, b_SteamLobbies, b_SteamInvite;

var UT2004OnlineSteamInteraction Steam;
var int LastSerial;
var bool bAutoOpened;

var localized string SteamPage;

function InitComponent(GUIController MyController, GUIComponent MyOwner)
{
	Super.InitComponent(MyController, MyOwner);
	Steam = class'UT2004OnlineSteamInteraction'.static.Get(MyController.ViewportOwner);
	LastSerial = -1;
	OnPreDraw = PanelPreDraw;
}

function bool PanelPreDraw(Canvas C)
{
	if (Steam == None)
		Steam = class'UT2004OnlineSteamInteraction'.static.Get(Controller.ViewportOwner);

	// Testhook (alleen voor screenshots zonder invoer): Steam-pagina direct openen.
	if (!bAutoOpened && class'UT2004OnlineMainMenu'.default.AutoOpenSteamPage && Controller.bCurMenuInitialized)
	{
		bAutoOpened = true;
		Controller.OpenMenu(SteamPage);
		return false;
	}
	if (Steam != None && Steam.Serial != LastSerial)
	{
		LastSerial = Steam.Serial;
		Refresh();
	}
	return false;
}

function Refresh()
{
	local bool bOn;

	if (Steam == None)
	{
		l_Status.Caption = class'UT2004OnlineSteamInteraction'.default.NotActiveText;
		bOn = false;
	}
	else
	{
		l_Status.Caption = Steam.StatusText();
		bOn = Steam.bLinked && Steam.bSteamOn;
	}

	if (bOn)
	{
		b_SteamHost.EnableMe();
		b_SteamInvite.EnableMe();
		if (Steam.Role == "host")
			b_SteamHost.Caption = "Steam: Host (open)";
		else
			b_SteamHost.Caption = default.b_SteamHost.Caption;
		if (Steam.InLobby())
			b_SteamInvite.EnableMe();
		else
			b_SteamInvite.DisableMe();
	}
	else
	{
		b_SteamHost.DisableMe();
		b_SteamInvite.DisableMe();
	}
	// Lobbies blijft klikbaar: de pagina legt uit waarom Steam niet werkt.
	b_SteamLobbies.EnableMe();
}

function bool ButtonClicked(GUIComponent Sender)
{
	if (Steam == None)
		return true;

	if (Sender == b_SteamHost)
	{
		// Lobby (openbaar) maken en de gewone Host Game-pagina openen; de lobby
		// wordt joinbaar zodra de listen server draait.
		Steam.Host(false);
		Controller.OpenMenu(Controller.GetMultiplayerPage());
	}
	else if (Sender == b_SteamLobbies)
		Controller.OpenMenu(SteamPage);
	else if (Sender == b_SteamInvite)
		Steam.Invite();
	return true;
}

defaultproperties
{
	SteamPage="UT2004Online.UT2004OnlineSteamPage"

	Begin Object Class=GUILabel Name=SteamStatusLabel
		Caption="Steam niet actief"
		TextAlign=TXTA_Right
		TextFont="UT2SmallFont"
		TextColor=(R=207,G=185,B=103,A=220)
		bTransparent=True
		bMultiLine=False
		ShadowColor=(A=200)
		ShadowOffsetX=1.000000
		ShadowOffsetY=1.000000
		WinLeft=0.000000
		WinTop=0.000000
		WinWidth=1.000000
		WinHeight=0.220000
		bBoundToParent=True
		bScaleToParent=True
		bAcceptsInput=False
		bNeverFocus=True
		RenderWeight=0.900000
	End Object
	l_Status=GUILabel'SteamStatusLabel'

	Begin Object Class=GUIButton Name=SteamHostButton
		Caption="Steam: Host"
		Hint="Maak een Steam-lobby en start een server; vrienden joinen via Steam (ook zonder open poorten)"
		StyleName="FooterButton"
		WinLeft=0.420000
		WinTop=0.250000
		WinWidth=0.580000
		WinHeight=0.230000
		TabOrder=20
		bBoundToParent=True
		bScaleToParent=True
		OnClick=UT2004OnlineSteamMenuPanel.ButtonClicked
		OnKeyEvent=SteamHostButton.InternalOnKeyEvent
	End Object
	b_SteamHost=GUIButton'SteamHostButton'

	Begin Object Class=GUIButton Name=SteamLobbiesButton
		Caption="Steam: Lobbies"
		Hint="Bekijk Steam-lobbies van andere UT2004 Online-spelers en join"
		StyleName="FooterButton"
		WinLeft=0.420000
		WinTop=0.500000
		WinWidth=0.580000
		WinHeight=0.230000
		TabOrder=21
		bBoundToParent=True
		bScaleToParent=True
		OnClick=UT2004OnlineSteamMenuPanel.ButtonClicked
		OnKeyEvent=SteamLobbiesButton.InternalOnKeyEvent
	End Object
	b_SteamLobbies=GUIButton'SteamLobbiesButton'

	Begin Object Class=GUIButton Name=SteamInviteButton
		Caption="Uitnodigen"
		Hint="Nodig Steam-vrienden uit voor je lobby"
		StyleName="FooterButton"
		WinLeft=0.420000
		WinTop=0.750000
		WinWidth=0.580000
		WinHeight=0.230000
		TabOrder=22
		bBoundToParent=True
		bScaleToParent=True
		OnClick=UT2004OnlineSteamMenuPanel.ButtonClicked
		OnKeyEvent=SteamInviteButton.InternalOnKeyEvent
	End Object
	b_SteamInvite=GUIButton'SteamInviteButton'

	RenderWeight=0.900000
}
