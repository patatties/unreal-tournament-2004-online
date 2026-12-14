// ============================================================================
// UT2004OnlineSteamLink
//
// TCP-verbinding met de Steam-sidecar in de launcher (127.0.0.1). Regelprotocol,
// zie docs\sidecar-protocol.md. Poort en token zet de launcher in de user-ini:
//   [UT2004Online.UT2004OnlineSteamLink]
//   SidecarPort=51234
//   SidecarToken=...
// Poort 0 = geen sidecar (game niet via de launcher gestart).
//
// Wordt beheerd door UT2004OnlineSteamInteraction (overleeft levelwissels);
// deze actor zelf leeft maar in een level.
// ============================================================================
class UT2004OnlineSteamLink extends TcpLink
	config(user)
	transient;

var config int SidecarPort;
var config string SidecarToken;

var UT2004OnlineSteamInteraction Steam;
var bool bOpened;

function bool Connect()
{
	local IpAddr A;

	if (SidecarPort <= 0)
		return false;

	LinkMode = MODE_Line;
	ReceiveMode = RMODE_Event;
	InLineMode = LMODE_auto;
	OutLineMode = LMODE_UNIX;

	if (BindPort() == 0)
	{
		log("UT2004Online: Steam-link kan geen lokale poort binden", 'UT2004Online');
		return false;
	}
	if (!StringToIpAddr("127.0.0.1", A))
		return false;
	A.Port = SidecarPort;
	return Open(A);
}

event Opened()
{
	bOpened = true;
	// MODE_Line + LMODE_UNIX: SendText zet zelf een LF achter de regel.
	SendText("HELLO" @ SidecarToken @ "1");
	if (Steam != None)
		Steam.LinkOpened(self);
}

event Closed()
{
	bOpened = false;
	if (Steam != None)
		Steam.LinkClosed(self);
}

event ReceivedLine(string Line)
{
	if (Steam != None)
		Steam.HandleLine(Line);
}

function SendLine(string S)
{
	if (bOpened && IsConnected())
		SendText(S);
}

event Destroyed()
{
	if (IsConnected())
		Close();
	Steam = None;
	Super.Destroyed();
}

defaultproperties
{
	SidecarPort=0
	SidecarToken=""
}
