// ============================================================================
// UT2004OnlineVersion
//
// Versie van de mod zoals die in het hoofdmenu verschijnt.
// tools\build-uscript.ps1 overschrijft dit bestand in de build-map met de
// echte versie (git describe / korte commit-hash). Deze ingecheckte waarde is
// alleen de terugval voor een handmatige build.
// ============================================================================
class UT2004OnlineVersion extends Object
	abstract;

var string VersionText;

defaultproperties
{
	VersionText="mod v0.0.0-dev"
}
