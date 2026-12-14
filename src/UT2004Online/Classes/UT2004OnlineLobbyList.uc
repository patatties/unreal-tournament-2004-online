// ============================================================================
// UT2004OnlineLobbyList
//
// Lijst met Steam-lobbies in de stijl van de UT2K4-serverbrowser.
// Lobbies met een ander protocol (andere modversie) worden grijs getekend en
// kunnen niet gejoind worden.
// ============================================================================
class UT2004OnlineLobbyList extends GUIMultiColumnList
	dependson(UT2004OnlineSteamInteraction);

var array<UT2004OnlineSteamInteraction.LobbyRow> Rows;
var localized string OtherVersionText, MineText, NotReadyText;
var color GreyColor;

function SetRows(array<UT2004OnlineSteamInteraction.LobbyRow> NewRows)
{
	local int i, OldItem;
	local string OldId;

	OldItem = CurrentListId();
	if (OldItem >= 0 && OldItem < Rows.Length)
		OldId = Rows[OldItem].Id;

	Clear();
	Rows = NewRows;
	for (i = 0; i < Rows.Length; i++)
		AddedItem();

	// Selectie behouden
	if (OldId != "")
		for (i = 0; i < Rows.Length; i++)
			if (Rows[i].Id == OldId)
			{
				SetIndex(GetListIndex(i));
				break;
			}
}

function Clear()
{
	ItemCount = 0;
	Rows.Remove(0, Rows.Length);
	Super.Clear();
}

function bool HasSelection()
{
	local int i;

	i = CurrentListId();
	return i >= 0 && i < Rows.Length;
}

function UT2004OnlineSteamInteraction.LobbyRow Selected()
{
	local UT2004OnlineSteamInteraction.LobbyRow Empty;

	if (HasSelection())
		return Rows[CurrentListId()];
	return Empty;
}

function MyOnDrawItem(Canvas Canvas, int i, float X, float Y, float W, float H, bool bSelected, bool bPending)
{
	local float CellLeft, CellWidth;
	local GUIStyles DrawStyle;
	local eMenuState St;
	local UT2004OnlineSteamInteraction.LobbyRow R;
	local string Ver, HostText;
	local color OldColor;

	R = Rows[SortData[i].SortItem];

	if (bSelected)
	{
		SelectedStyle.Draw(Canvas, MSAT_Pressed, X, Y - 2, W, H + 2);
		DrawStyle = SelectedStyle;
	}
	else
		DrawStyle = Style;

	// Andere versie: grijs (uitgeschakelde stand van de stijl).
	if (R.bOk)
		St = MenuState;
	else
		St = MSAT_Disabled;

	HostText = R.Host;
	if (R.ServerName != "" && R.ServerName != R.Host)
		HostText = R.Host $ " - " $ R.ServerName;
	if (R.bMine)
		HostText = HostText @ MineText;

	Ver = R.Version;
	if (!R.bOk)
		Ver = Ver @ OtherVersionText;
	else if (!R.bReady)
		Ver = Ver @ NotReadyText;

	// Uitgeschakelde stand van de stijl is op het blauwe raster bijna onleesbaar:
	// tijdelijk een lichter grijs (stijlen zijn gedeeld, dus daarna terugzetten).
	if (!R.bOk)
	{
		OldColor = DrawStyle.FontColors[St];
		DrawStyle.FontColors[St] = GreyColor;
	}

	GetCellLeftWidth(0, CellLeft, CellWidth);
	DrawStyle.DrawText(Canvas, St, CellLeft, Y, CellWidth, H, TXTA_Left, HostText, FontScale);
	GetCellLeftWidth(1, CellLeft, CellWidth);
	DrawStyle.DrawText(Canvas, St, CellLeft, Y, CellWidth, H, TXTA_Left, R.Map, FontScale);
	GetCellLeftWidth(2, CellLeft, CellWidth);
	DrawStyle.DrawText(Canvas, St, CellLeft, Y, CellWidth, H, TXTA_Left, R.GameType, FontScale);
	GetCellLeftWidth(3, CellLeft, CellWidth);
	DrawStyle.DrawText(Canvas, St, CellLeft, Y, CellWidth, H, TXTA_Center, R.Players, FontScale);
	GetCellLeftWidth(4, CellLeft, CellWidth);
	DrawStyle.DrawText(Canvas, St, CellLeft, Y, CellWidth, H, TXTA_Left, Ver, FontScale);

	if (!R.bOk)
		DrawStyle.FontColors[St] = OldColor;
}

function string GetSortString(int i)
{
	local string S;

	switch (SortColumn)
	{
	case 1: S = Rows[i].Map; break;
	case 2: S = Rows[i].GameType; break;
	case 3: S = Rows[i].Players; break;
	case 4: S = Rows[i].Version; break;
	default: S = Rows[i].Host; break;
	}
	// Compatibele lobbies altijd eerst.
	if (Rows[i].bOk)
		return "0" $ Caps(S);
	return "1" $ Caps(S);
}

defaultproperties
{
	GreyColor=(R=150,G=150,B=150,A=255)
	OtherVersionText="(andere versie)"
	MineText="(jij)"
	NotReadyText="(wacht op server)"
	ColumnHeadings(0)="Host"
	ColumnHeadings(1)="Map"
	ColumnHeadings(2)="Speltype"
	ColumnHeadings(3)="Spelers"
	ColumnHeadings(4)="Versie"
	InitColumnPerc(0)=0.340000
	InitColumnPerc(1)=0.180000
	InitColumnPerc(2)=0.180000
	InitColumnPerc(3)=0.100000
	InitColumnPerc(4)=0.200000
	ExpandLastColumn=True
	SortColumn=0
	bVisibleWhenEmpty=True
	SelectedStyleName="BrowserListSelection"
	StyleName="ServerBrowserGrid"
	OnDrawItem=UT2004OnlineLobbyList.MyOnDrawItem
	RenderWeight=1.000000
}
