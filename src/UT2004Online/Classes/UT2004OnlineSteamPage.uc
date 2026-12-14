// ============================================================================
// UT2004OnlineSteamPage
//
// Steam-lobbybrowser (Spacewar 480, gefilterd op game=unreal-tournament-2004).
// Lijst: Host, Map, Speltype, Spelers, Versie. Lobbies met een andere
// modversie zijn grijs en kunnen niet gejoind worden (met uitleg).
// Verder: hosten (openbaar / alleen vrienden), verlaten, vrienden uitnodigen
// (eigen lijst; de Steam-overlay zit niet in het gamevenster).
// ============================================================================
class UT2004OnlineSteamPage extends LargeWindow
	dependson(UT2004OnlineSteamInteraction);

var automated GUILabel              l_Status, l_Message, l_Friends;
var automated GUIMultiColumnListBox lb_Lobbies;
var automated moCheckBox            ch_Compatible;
var automated GUIButton             b_Refresh, b_Join, b_HostPublic, b_HostFriends, b_Leave;
var automated GUIListBox            lb_Friends;
var automated GUIButton             b_InviteFriend, b_Overlay;

var UT2004OnlineLobbyList li_Lobbies;
var UT2004OnlineSteamInteraction Steam;
var int LastSerial, LastListSerial, LastFriendSerial;
var bool bRequestedOnOpen;

var localized string AcceptInviteText, JoinText;

function InitComponent(GUIController MyController, GUIComponent MyOwner)
{
	Super.InitComponent(MyController, MyOwner);
	Steam = class'UT2004OnlineSteamInteraction'.static.Get(MyController.ViewportOwner);
	li_Lobbies = UT2004OnlineLobbyList(lb_Lobbies.List);
	if (li_Lobbies != None)
	{
		li_Lobbies.OnChange = LobbySelected;
		li_Lobbies.OnDblClick = LobbyDblClick;
	}
	ch_Compatible.Checked(false);
	ch_Compatible.OnChange = CompatibleChanged;
	LastSerial = -1;
	LastListSerial = -1;
	LastFriendSerial = -1;
	OnPreDraw = PagePreDraw;
}

event Opened(GUIComponent Sender)
{
	Super.Opened(Sender);
	bRequestedOnOpen = false;
}

function bool PagePreDraw(Canvas C)
{
	FloatingPreDraw(C);
	if (Steam == None)
		return false;

	// Eerste keer dat de link klaar is: lijsten ophalen.
	if (!bRequestedOnOpen && Steam.bLinked)
	{
		bRequestedOnOpen = true;
		if (Steam.bSteamOn)
		{
			Steam.RequestList(ch_Compatible.IsChecked());
			Steam.RequestFriends();
		}
	}
	if (Steam.ListSerial != LastListSerial)
	{
		LastListSerial = Steam.ListSerial;
		if (li_Lobbies != None)
			li_Lobbies.SetRows(Steam.Lobbies);
		LastSerial = -1;
	}
	if (Steam.FriendSerial != LastFriendSerial)
	{
		LastFriendSerial = Steam.FriendSerial;
		FillFriends();
	}
	if (Steam.Serial != LastSerial)
	{
		LastSerial = Steam.Serial;
		Refresh();
	}
	return false;
}

function FillFriends()
{
	local int i;
	local string N;

	lb_Friends.List.Clear();
	for (i = 0; i < Steam.Friends.Length; i++)
	{
		N = Steam.Friends[i].Name;
		if (!Steam.Friends[i].bOnline)
			N = N @ "(offline)";
		lb_Friends.List.Add(N, None, Steam.Friends[i].Id);
	}
}

function Refresh()
{
	local bool bOn, bIn;
	local UT2004OnlineSteamInteraction.LobbyRow R;

	bOn = Steam.bLinked && Steam.bSteamOn;
	bIn = Steam.InLobby();
	l_Status.Caption = Steam.StatusText();
	if (!bOn)
		l_Message.Caption = "LAN en internet werken gewoon via Join Game / Host Game.";
	else
		l_Message.Caption = Steam.LastMessage;

	SetEnabled(b_Refresh, bOn && !Steam.bListing);
	SetEnabled(b_HostPublic, bOn && Steam.Role != "host");
	SetEnabled(b_HostFriends, bOn && Steam.Role != "host");
	SetEnabled(b_Leave, bOn && bIn);
	SetEnabled(b_InviteFriend, bOn && bIn);
	SetEnabled(b_Overlay, bOn && bIn);
	SetEnabled(ch_Compatible, bOn);

	// Join: geselecteerde compatibele lobby, of een openstaande uitnodiging.
	b_Join.Caption = JoinText;
	if (bOn && li_Lobbies != None && li_Lobbies.HasSelection())
	{
		R = li_Lobbies.Selected();
		SetEnabled(b_Join, R.bOk && R.bReady && !R.bMine);
		if (!R.bOk)
			l_Message.Caption = "Andere modversie (" $ R.Version $ ", protocol " $ R.Proto $ "; jij: " $ Steam.Proto $ "). Joinen kan niet; werk de mod bij of vraag de host dat te doen.";
	}
	else if (bOn && Steam.InviteLobby != "")
	{
		b_Join.Caption = AcceptInviteText;
		SetEnabled(b_Join, true);
	}
	else
		SetEnabled(b_Join, false);
}

function SetEnabled(GUIComponent C, bool b)
{
	if (b)
		C.EnableMe();
	else
		C.DisableMe();
}

function LobbySelected(GUIComponent Sender)
{
	LastSerial = -1; // Refresh bij de volgende frame
}

function bool LobbyDblClick(GUIComponent Sender)
{
	JoinSelected();
	return true;
}

function CompatibleChanged(GUIComponent Sender)
{
	if (Steam != None && Steam.bLinked && Steam.bSteamOn)
		Steam.RequestList(ch_Compatible.IsChecked());
}

function JoinSelected()
{
	local UT2004OnlineSteamInteraction.LobbyRow R;

	if (li_Lobbies != None && li_Lobbies.HasSelection())
	{
		R = li_Lobbies.Selected();
		if (!R.bOk)
		{
			Steam.SetMessage("Andere modversie (" $ R.Version $ "): joinen kan niet.");
			return;
		}
		Steam.Join(R.Id);
	}
	else if (Steam.InviteLobby != "")
		Steam.Join(Steam.InviteLobby);
}

function bool ButtonClicked(GUIComponent Sender)
{
	if (Steam == None)
		return true;

	switch (Sender)
	{
	case b_Refresh:
		Steam.RequestList(ch_Compatible.IsChecked());
		Steam.RequestFriends();
		break;
	case b_Join:
		JoinSelected();
		break;
	case b_HostPublic:
	case b_HostFriends:
		Steam.Host(Sender == b_HostFriends);
		Controller.ReplaceMenu(Controller.GetMultiplayerPage());
		break;
	case b_Leave:
		Steam.Leave();
		break;
	case b_InviteFriend:
		if (lb_Friends.List.GetExtra() != "")
			Steam.Invite(lb_Friends.List.GetExtra());
		else
			Steam.SetMessage("Kies eerst een vriend in de lijst.");
		break;
	case b_Overlay:
		Steam.Invite();
		break;
	}
	return true;
}

defaultproperties
{
	WindowName="Steam - UT2004 Online"
	AcceptInviteText="Uitnodiging aannemen"
	JoinText="Join"

	WinLeft=0.080000
	WinTop=0.080000
	WinWidth=0.840000
	WinHeight=0.840000

	Begin Object Class=GUILabel Name=StatusLabel
		Caption="Steam niet actief"
		TextAlign=TXTA_Left
		FontScale=FNS_Small
		StyleName="TextLabel"
		WinLeft=0.030000
		WinTop=0.065000
		WinWidth=0.940000
		WinHeight=0.045000
		bBoundToParent=True
		bScaleToParent=True
	End Object
	l_Status=GUILabel'StatusLabel'

	Begin Object Class=GUIMultiColumnListBox Name=LobbyListBox
		DefaultListClass="UT2004Online.UT2004OnlineLobbyList"
		bVisibleWhenEmpty=True
		OnCreateComponent=LobbyListBox.InternalOnCreateComponent
		StyleName="ServerBrowserGrid"
		WinLeft=0.030000
		WinTop=0.115000
		WinWidth=0.940000
		WinHeight=0.430000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=0
	End Object
	lb_Lobbies=GUIMultiColumnListBox'LobbyListBox'

	Begin Object Class=moCheckBox Name=CompatibleCheck
		Caption="Alleen compatibele versies"
		Hint="Toon alleen lobbies met dezelfde modversie (protocol)"
		CaptionWidth=0.900000
		bSquare=True
		ComponentJustification=TXTA_Left
		OnCreateComponent=CompatibleCheck.InternalOnCreateComponent
		WinLeft=0.030000
		WinTop=0.555000
		WinWidth=0.360000
		WinHeight=0.040000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=1
	End Object
	ch_Compatible=moCheckBox'CompatibleCheck'

	Begin Object Class=GUIButton Name=RefreshButton
		Caption="Vernieuwen"
		Hint="Lobbylijst en vrienden opnieuw ophalen"
		WinLeft=0.030000
		WinTop=0.610000
		WinWidth=0.170000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=2
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=RefreshButton.InternalOnKeyEvent
	End Object
	b_Refresh=GUIButton'RefreshButton'

	Begin Object Class=GUIButton Name=JoinButton
		Caption="Join"
		Hint="Join de geselecteerde lobby (verbindt via Steam, geen open poorten nodig)"
		WinLeft=0.220000
		WinTop=0.610000
		WinWidth=0.170000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=3
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=JoinButton.InternalOnKeyEvent
	End Object
	b_Join=GUIButton'JoinButton'

	Begin Object Class=GUIButton Name=HostPublicButton
		Caption="Host (openbaar)"
		Hint="Openbare Steam-lobby maken en een server starten"
		WinLeft=0.410000
		WinTop=0.610000
		WinWidth=0.180000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=4
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=HostPublicButton.InternalOnKeyEvent
	End Object
	b_HostPublic=GUIButton'HostPublicButton'

	Begin Object Class=GUIButton Name=HostFriendsButton
		Caption="Host (vrienden)"
		Hint="Lobby alleen voor Steam-vrienden maken en een server starten"
		WinLeft=0.610000
		WinTop=0.610000
		WinWidth=0.180000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=5
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=HostFriendsButton.InternalOnKeyEvent
	End Object
	b_HostFriends=GUIButton'HostFriendsButton'

	Begin Object Class=GUIButton Name=LeaveButton
		Caption="Verlaten"
		Hint="Steam-lobby verlaten"
		WinLeft=0.810000
		WinTop=0.610000
		WinWidth=0.160000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=6
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=LeaveButton.InternalOnKeyEvent
	End Object
	b_Leave=GUIButton'LeaveButton'

	Begin Object Class=GUILabel Name=FriendsLabel
		Caption="Steam-vrienden"
		TextAlign=TXTA_Left
		FontScale=FNS_Small
		StyleName="TextLabel"
		WinLeft=0.030000
		WinTop=0.680000
		WinWidth=0.400000
		WinHeight=0.040000
		bBoundToParent=True
		bScaleToParent=True
	End Object
	l_Friends=GUILabel'FriendsLabel'

	Begin Object Class=GUIListBox Name=FriendsListBox
		bVisibleWhenEmpty=True
		OnCreateComponent=FriendsListBox.InternalOnCreateComponent
		StyleName="ServerBrowserGrid"
		WinLeft=0.030000
		WinTop=0.725000
		WinWidth=0.400000
		WinHeight=0.220000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=7
	End Object
	lb_Friends=GUIListBox'FriendsListBox'

	Begin Object Class=GUIButton Name=InviteFriendButton
		Caption="Uitnodigen"
		Hint="Geselecteerde vriend uitnodigen voor je lobby"
		WinLeft=0.450000
		WinTop=0.725000
		WinWidth=0.200000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=8
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=InviteFriendButton.InternalOnKeyEvent
	End Object
	b_InviteFriend=GUIButton'InviteFriendButton'

	Begin Object Class=GUIButton Name=OverlayButton
		Caption="Steam-overlay"
		Hint="Steam-uitnodigingsvenster openen (als de overlay beschikbaar is)"
		WinLeft=0.670000
		WinTop=0.725000
		WinWidth=0.200000
		WinHeight=0.050000
		bBoundToParent=True
		bScaleToParent=True
		TabOrder=9
		OnClick=UT2004OnlineSteamPage.ButtonClicked
		OnKeyEvent=OverlayButton.InternalOnKeyEvent
	End Object
	b_Overlay=GUIButton'OverlayButton'

	Begin Object Class=GUILabel Name=MessageLabel
		Caption=""
		TextAlign=TXTA_Left
		FontScale=FNS_Small
		StyleName="TextLabel"
		bMultiLine=True
		WinLeft=0.450000
		WinTop=0.790000
		WinWidth=0.520000
		WinHeight=0.160000
		bBoundToParent=True
		bScaleToParent=True
	End Object
	l_Message=GUILabel'MessageLabel'
}
