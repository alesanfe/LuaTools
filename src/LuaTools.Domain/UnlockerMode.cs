using System.Text.Json.Serialization;

namespace LuaTools.Domain;

/// <summary>
/// The Steam fixes. Mutually exclusive: only one is active at a time. Each fetches its own files
/// from its own release; switching overwrites as needed but doesn't delete old files.
///
/// The member names are what land in the settings file, and they are deliberately new: no
/// value written by an older build ("SteamTools", "OpenSteamTools", "OpenSteamToolsNightly",
/// "CloudRedirect") parses into this enum. That is what makes <see cref="Services.ModeMigration"/>
/// inherently one-shot. An unparseable value is by definition pre-migration, so no marker flag is
/// needed. Reusing "OpenSteamTools" here would have silently reinterpreted every old stable-OST
/// user as being on the nightly channel.
/// </summary>
public enum UnlockerMode
{
    Ost,     // OpenSteamTools: the nightly channel (madoiscool/OST-Nightly)
    Bst,     // BetterSteamTools: the fork (madoiscool/BetterSteamTools)
    Custom,  // the user manages their own unlocker; the app places nothing
}

