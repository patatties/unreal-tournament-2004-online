// ============================================================================
// UT2004OnlineSteamInteraction
//
// Lokale Interaction (hangt aan de Player, overleeft levelwissels) die de
// verbinding met de Steam-sidecar beheert en de Steam-toestand bijhoudt voor
// de menu's. Zie docs\sidecar-protocol.md.
//
// - Maakt per level een UT2004OnlineSteamLink (TcpLink) aan; bij een
//   levelwissel wordt die opgeruimd (geen actor-referenties over levels heen).
// - Host: draait de game een listen server terwijl wij een Steam-lobby hosten,
//   dan gaat elke 5 s "SERVER port= map= ..." naar de sidecar.
// - Terug in het menu na host of client te zijn geweest: LEAVE.
// - Event JOINED port=N: "open 127.0.0.1:N" (de sidecar-relay).
// - Event OPEN url=... name=...: launcher-optie --host, open de listen server.
//
// Alleen client-side; hoort niet in ServerPackages.
// ============================================================================
class UT2004OnlineSteamInteraction extends Interaction;

struct LobbyRow
{
	var string Id, Host, ServerName, Map, GameType, Players, Version, Proto;
	var bool bOk, bReady, bMine;
};

struct FriendRow
{
	var string Id, Name;
	var bool bOnline;
};

var UT2004OnlineSteamLink Link;

var bool   bLinked;       // TCP open en WELCOME ontvangen
var bool   bSteamOn;      // sidecar meldt: Steam actief
var string PersonaName, Reason, Role, LobbyId, Proto, ModVersion;
var int    Members, RelayPort;
var bool   bServerReady;

var array<LobbyRow>  Lobbies, PendingLobbies;
var array<FriendRow> Friends, PendingFriends;
var bool   bListing, bFriendsListing;
var string LastMessage;
var string InviteLobby, InviteFrom;

var int    Serial;        // telt op bij elke wijziging (menu's vergelijken dit)
var int    ListSerial;    // telt op als de lobbylijst opnieuw is binnengekomen
var int    FriendSerial;

var float  RetryIn, ServerUpdateIn;
var bool   bWasServer, bWasClient;
var string HostName;      // servernaam van --host, gezet zodra de listen server draait
var bool   bEverLinked;
var float  ClientIdle;    // zo lang client in een lobby, maar niet (meer) verbonden of aan het verbinden

var localized string NotActiveText, NoLauncherText, ConnectingText, HostReadyText, HostWaitText;

// ---------------------------------------------------------------------------
// Ophalen / aanmaken (een per Player)
// ---------------------------------------------------------------------------
static function UT2004OnlineSteamInteraction Get(Player P)
{
	local int i;
	local Interaction I2;

	if (P == None)
		return None;
	for (i = 0; i < P.LocalInteractions.Length; i++)
		if (UT2004OnlineSteamInteraction(P.LocalInteractions[i]) != None)
			return UT2004OnlineSteamInteraction(P.LocalInteractions[i]);
	if (P.InteractionMaster == None)
		return None;
	I2 = P.InteractionMaster.AddInteraction("UT2004Online.UT2004OnlineSteamInteraction", P);
	return UT2004OnlineSteamInteraction(I2);
}

event Initialized()
{
	RetryIn = 0;
	log("UT2004Online: Steam-interaction actief (sidecar-poort" @ class'UT2004OnlineSteamLink'.default.SidecarPort $ ")", 'UT2004Online');
}

// ---------------------------------------------------------------------------
// Link per level
// ---------------------------------------------------------------------------
function bool HasSidecar()
{
	return class'UT2004OnlineSteamLink'.default.SidecarPort > 0;
}

function EnsureLink()
{
	local PlayerController PC;

	if (Link != None && Link.bDeleteMe)
		Link = None;
	if (Link != None || !HasSidecar() || ViewportOwner == None)
		return;
	PC = ViewportOwner.Actor;
	if (PC == None || PC.Level == None)
		return;
	// Het introlevel (CinematicGame) gaat vanzelf over in Entry. Een OPEN of JOINED die daar binnenkomt, raakt bij die wissel kwijt.
	if (!bEverLinked && PC.Level.Game != None && PC.Level.Game.IsA('CinematicGame'))
		return;
	Link = PC.Spawn(class'UT2004OnlineSteamLink');
	if (Link == None)
		return;
	Link.Steam = self;
	if (!Link.Connect())
	{
		Link.Steam = None;
		Link.Destroy();
		Link = None;
	}
}

function DropLink()
{
	if (Link != None)
	{
		Link.Steam = None;
		if (!Link.bDeleteMe)
			Link.Destroy();
	}
	Link = None;
	if (bLinked)
	{
		bLinked = false;
		Serial++;
	}
}

event NotifyLevelChange()
{
	DropLink();
	RetryIn = 0.5;
}

function LinkOpened(UT2004OnlineSteamLink L);

function LinkClosed(UT2004OnlineSteamLink L)
{
	if (L == Link)
	{
		Link = None;
		bLinked = false;
		RetryIn = 3.0;
		Serial++;
	}
}

function Tick(float DeltaTime)
{
	local PlayerController PC;
	local LevelInfo Lvl;

	if (ViewportOwner == None)
		return;
	PC = ViewportOwner.Actor;
	if (PC == None)
		return;
	Lvl = PC.Level;

	if (Link == None || Link.bDeleteMe)
	{
		Link = None;
		RetryIn -= DeltaTime;
		if (RetryIn <= 0)
		{
			RetryIn = 3.0;
			EnsureLink();
		}
	}
	if (Lvl == None)
		return;
	if (HostName != "" && Lvl.NetMode == NM_ListenServer && Lvl.Game != None && Lvl.Game.GameReplicationInfo != None)
	{
		// Niet in de ini bewaren: geldt alleen voor deze server.
		Lvl.Game.GameReplicationInfo.ServerName = HostName;
		HostName = "";
	}
	if (!bLinked)
		return;

	// Host: listen server melden; terug in het menu = lobby sluiten.
	if (Role == "host")
	{
		if (Lvl.NetMode == NM_ListenServer)
		{
			bWasServer = true;
			ServerUpdateIn -= DeltaTime;
			if (ServerUpdateIn <= 0)
			{
				ServerUpdateIn = 5.0;
				SendServerInfo(Lvl);
			}
		}
		else if (bWasServer && Lvl.NetMode == NM_Standalone && !Lvl.IsPendingConnection())
		{
			bWasServer = false;
			Leave();
		}
	}
	else if (Role == "client")
	{
		if (Lvl.NetMode == NM_Client || Lvl.IsPendingConnection())
		{
			if (Lvl.NetMode == NM_Client)
				bWasClient = true;
			ClientIdle = 0;
		}
		else if (Lvl.NetMode == NM_Standalone)
		{
			// Verbinden nooit gelukt (bv. server net gestopt): na 15 s ook uit de lobby.
			ClientIdle += DeltaTime;
			if (bWasClient || ClientIdle > 15.0)
			{
				bWasClient = false;
				ClientIdle = 0;
				Leave();
			}
		}
	}
}

function SendServerInfo(LevelInfo Lvl)
{
	local string Addr, MapName, GameName, SrvName;
	local int Port, i, NumP, MaxP;

	Addr = Lvl.GetAddressURL();
	i = InStr(Addr, ":");
	while (i >= 0)
	{
		Addr = Mid(Addr, i + 1);
		i = InStr(Addr, ":");
	}
	Port = int(Addr);
	if (Port <= 0)
		Port = 7777;

	MapName = string(Lvl);
	i = InStr(MapName, ".");
	if (i > 0)
		MapName = Left(MapName, i);

	if (Lvl.Game != None)
	{
		GameName = Lvl.Game.GameName;
		NumP = Lvl.Game.NumPlayers;
		MaxP = Lvl.Game.MaxPlayers;
		if (Lvl.Game.GameReplicationInfo != None)
			SrvName = Lvl.Game.GameReplicationInfo.ServerName;
	}
	Send("SERVER port=" $ Port @ "map=" $ Esc(MapName) @ "gametype=" $ Esc(GameName) @ "players=" $ NumP @ "maxplayers=" $ MaxP @ "name=" $ Esc(SrvName));
}

// ---------------------------------------------------------------------------
// Commando's (vanuit de menu's)
// ---------------------------------------------------------------------------
function bool Send(string Line)
{
	if (Link == None || !bLinked)
		return false;
	Link.SendLine(Line);
	return true;
}

function bool CanUseSteam()
{
	if (bLinked && bSteamOn)
		return true;
	SetMessage(StatusText());
	return false;
}

function Host(bool bFriendsOnly)
{
	if (!CanUseSteam())
		return;
	if (bFriendsOnly)
		Send("HOST friends");
	else
		Send("HOST public");
}

function RequestList(bool bOnlyCompatible)
{
	if (!CanUseSteam())
		return;
	PendingLobbies.Length = 0;
	bListing = true;
	if (bOnlyCompatible)
		Send("LIST compatible");
	else
		Send("LIST");
	Serial++;
}

function RequestFriends()
{
	if (!CanUseSteam())
		return;
	PendingFriends.Length = 0;
	bFriendsListing = true;
	Send("FRIENDS");
}

function Join(string Id)
{
	if (!CanUseSteam() || Id == "")
		return;
	Send("JOIN" @ Id);
}

function Invite(optional string FriendId)
{
	if (!CanUseSteam())
		return;
	if (LobbyId == "" || LobbyId == "0")
	{
		SetMessage("Eerst hosten of een lobby joinen, dan kun je uitnodigen.");
		return;
	}
	if (FriendId != "")
		Send("INVITE" @ FriendId);
	else
		Send("INVITE");
}

function Leave()
{
	Send("LEAVE");
}

function SetMessage(string M)
{
	LastMessage = M;
	Serial++;
}

function string StatusText()
{
	if (!bLinked)
	{
		if (!HasSidecar())
			return NoLauncherText;
		return ConnectingText;
	}
	if (!bSteamOn)
		return NotActiveText;
	if (Role == "host")
	{
		if (bServerReady)
			return "Steam:" @ PersonaName @ "-" @ HostReadyText;
		return "Steam:" @ PersonaName @ "-" @ HostWaitText;
	}
	if (Role == "client")
		return "Steam:" @ PersonaName @ "- in een lobby (" $ Members @ "spelers)";
	return "Steam:" @ PersonaName;
}

function bool InLobby()
{
	return LobbyId != "" && LobbyId != "0";
}

// ---------------------------------------------------------------------------
// Regels van de sidecar
// ---------------------------------------------------------------------------
function HandleLine(string Line)
{
	local string Verb;
	local int i;
	local LobbyRow R;
	local FriendRow F;

	i = InStr(Line, " ");
	if (i < 0)
		Verb = Line;
	else
		Verb = Left(Line, i);
	Line = " " $ Line $ " ";

	switch (Caps(Verb))
	{
	case "WELCOME":
		bLinked = true;
		bEverLinked = true;
		bSteamOn = Val(Line, "steam") == "1";
		PersonaName = Val(Line, "name");
		Proto = Val(Line, "proto");
		ModVersion = Val(Line, "modver");
		log("UT2004Online: sidecar verbonden, Steam" @ bSteamOn, 'UT2004Online');
		break;

	case "STATUS":
		bSteamOn = Val(Line, "steam") == "1";
		if (Val(Line, "name") != "")
			PersonaName = Val(Line, "name");
		Reason = Val(Line, "reason");
		LobbyId = Val(Line, "lobby");
		Role = Val(Line, "role");
		Members = int(Val(Line, "members"));
		RelayPort = int(Val(Line, "relayport"));
		bServerReady = Val(Line, "ready") == "1";
		break;

	case "HOSTING":
		LobbyId = Val(Line, "lobby");
		Role = "host";
		bWasServer = false;
		ServerUpdateIn = 0;
		LastMessage = "Steam-lobby gemaakt. Start nu een server via Host Game; vrienden kunnen joinen zodra die draait.";
		break;

	case "LOBBY":
		R.Id = Val(Line, "id");
		R.Host = Val(Line, "host");
		R.ServerName = Val(Line, "name");
		R.Map = Val(Line, "map");
		R.GameType = Val(Line, "gametype");
		R.Players = Val(Line, "players") $ "/" $ Val(Line, "max");
		R.Version = Val(Line, "version");
		R.Proto = Val(Line, "proto");
		R.bOk = Val(Line, "ok") == "1";
		R.bReady = Val(Line, "ready") == "1";
		R.bMine = Val(Line, "mine") == "1";
		PendingLobbies[PendingLobbies.Length] = R;
		return; // pas bij LOBBYEND tonen

	case "LOBBYEND":
		Lobbies = PendingLobbies;
		PendingLobbies.Length = 0;
		bListing = false;
		ListSerial++;
		if (Lobbies.Length == 0)
			LastMessage = "Geen Steam-lobbies gevonden.";
		else
			LastMessage = Lobbies.Length @ "lobby('s) gevonden.";
		break;

	case "FRIEND":
		F.Id = Val(Line, "id");
		F.Name = Val(Line, "name");
		F.bOnline = Val(Line, "online") == "1";
		PendingFriends[PendingFriends.Length] = F;
		return;

	case "FRIENDEND":
		Friends = PendingFriends;
		PendingFriends.Length = 0;
		bFriendsListing = false;
		FriendSerial++;
		break;

	case "JOINING":
		LastMessage = "Bezig met joinen...";
		break;

	case "JOINED":
		LobbyId = Val(Line, "lobby");
		Role = "client";
		RelayPort = int(Val(Line, "port"));
		bWasClient = false;
		ClientIdle = 0;
		InviteLobby = "";
		LastMessage = "Verbinden met" @ Val(Line, "host") @ "via Steam...";
		Serial++;
		TravelToRelay(RelayPort);
		return;

	case "OPEN":
		HostName = Val(Line, "name");
		LastMessage = "Server starten...";
		Serial++;
		OpenServer(Val(Line, "url"));
		return;

	case "INVITED":
		InviteLobby = Val(Line, "lobby");
		InviteFrom = Val(Line, "from");
		LastMessage = "Uitnodiging van" @ InviteFrom $ ". Open Steam: Lobbies en klik Uitnodiging aannemen.";
		break;

	case "MEMBER":
		Members = int(Val(Line, "members"));
		if (Val(Line, "joined") == "1")
			LastMessage = Val(Line, "name") @ "is in de lobby.";
		else
			LastMessage = Val(Line, "name") @ "heeft de lobby verlaten.";
		break;

	case "LOBBYCLOSED":
		LobbyId = "";
		Role = "none";
		LastMessage = "Lobby gesloten:" @ Val(Line, "reason");
		break;

	case "LEFT":
		LobbyId = "";
		Role = "none";
		bWasServer = false;
		bWasClient = false;
		bServerReady = false;
		LastMessage = "Lobby verlaten.";
		break;

	case "OK":
		if (Val(Line, "cmd") == "INVITE")
		{
			if (Val(Line, "friend") != "")
				LastMessage = "Uitgenodigd:" @ Val(Line, "friend");
			else if (Val(Line, "overlay") == "1")
				LastMessage = "Steam-uitnodigingsvenster geopend.";
			else
				LastMessage = "De Steam-overlay is hier niet beschikbaar: kies een vriend in de lijst en klik Uitnodigen.";
		}
		else
			return;
		break;

	case "ERROR":
		if (Val(Line, "code") == "incompatible")
			LastMessage = "Kan niet joinen:" @ Val(Line, "msg");
		else
			LastMessage = Val(Line, "msg");
		bListing = false;
		break;

	default:
		return;
	}
	Serial++;
}

// Zoals de knop LISTEN op de Host Game-pagina (UT2K4GamePageMP.StartGame).
function OpenServer(string URL)
{
	if (URL == "" || ViewportOwner == None || ViewportOwner.Actor == None)
		return;
	log("UT2004Online: listen server starten:" @ URL, 'UT2004Online');
	if (GUIController(ViewportOwner.GUIController) != None)
		GUIController(ViewportOwner.GUIController).CloseAll(false, true);
	ViewportOwner.Actor.ClientTravel(URL, TRAVEL_Absolute, false);
}

function TravelToRelay(int Port)
{
	local PlayerController PC;

	if (Port <= 0 || ViewportOwner == None)
		return;
	PC = ViewportOwner.Actor;
	if (PC == None)
		return;
	log("UT2004Online: Steam-join via relay 127.0.0.1:" $ Port, 'UT2004Online');
	if (GUIController(ViewportOwner.GUIController) != None)
		GUIController(ViewportOwner.GUIController).CloseAll(false, true);
	PC.ClientTravel("127.0.0.1:" $ Port, TRAVEL_Absolute, false);
}

// ---------------------------------------------------------------------------
// Hulpjes: sleutel=waarde uit een regel, %-escaping (zoals ControlProtocol.cs)
// ---------------------------------------------------------------------------
static function string Val(string PaddedLine, string Key)
{
	local int i, j;
	local string S;

	i = InStr(PaddedLine, " " $ Key $ "=");
	if (i < 0)
		return "";
	S = Mid(PaddedLine, i + Len(Key) + 2);
	j = InStr(S, " ");
	if (j >= 0)
		S = Left(S, j);
	return Unesc(S);
}

static function int HexVal(string C)
{
	local int A;

	A = Asc(Caps(C));
	if (A >= 48 && A <= 57)
		return A - 48;
	if (A >= 65 && A <= 70)
		return A - 55;
	return -1;
}

static function int ParseHex(string S)
{
	local int i, v, d;

	v = 0;
	for (i = 0; i < Len(S); i++)
	{
		d = HexVal(Mid(S, i, 1));
		if (d < 0)
			return -1;
		v = v * 16 + d;
	}
	return v;
}

static function string Unesc(string S)
{
	local string Out, C;
	local int i, v;

	if (InStr(S, "%") < 0)
		return S;
	for (i = 0; i < Len(S); i++)
	{
		C = Mid(S, i, 1);
		if (C == "%")
		{
			if (Caps(Mid(S, i + 1, 1)) == "U" && i + 5 < Len(S))
			{
				v = ParseHex(Mid(S, i + 2, 4));
				if (v > 0 && Len(Mid(S, i + 2, 4)) == 4)
				{
					Out = Out $ Chr(v);
					i += 5;
					continue;
				}
			}
			v = ParseHex(Mid(S, i + 1, 2));
			if (v >= 0 && Len(Mid(S, i + 1, 2)) == 2)
			{
				Out = Out $ Chr(v);
				i += 2;
				continue;
			}
		}
		Out = Out $ C;
	}
	return Out;
}

static function string Esc(string S)
{
	local string Out, C;
	local int i, A;

	if (Len(S) > 64)
		S = Left(S, 64);
	for (i = 0; i < Len(S); i++)
	{
		C = Mid(S, i, 1);
		A = Asc(C);
		if (A > 32 && A < 127 && C != "%" && C != "=")
			Out = Out $ C;
		else if (A < 256)
			Out = Out $ "%" $ Hex2(A);
		else
			Out = Out $ "%u" $ Hex2(A / 256) $ Hex2(A % 256);
	}
	return Out;
}

static function string Hex2(int V)
{
	local string H;

	H = "0123456789ABCDEF";
	return Mid(H, (V / 16) % 16, 1) $ Mid(H, V % 16, 1);
}

defaultproperties
{
	bActive=False
	bVisible=False
	bRequiresTick=True
	Role="none"
	NotActiveText="Steam niet actief"
	NoLauncherText="Steam niet beschikbaar (start de game via de launcher)"
	ConnectingText="Steam: verbinden met de launcher..."
	HostReadyText="lobby open, server draait"
	HostWaitText="lobby open, start een server (Host Game)"
}
