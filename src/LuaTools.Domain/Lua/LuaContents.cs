using System.IO;
using System.Text.RegularExpressions;

namespace LuaTools.Domain.Lua;


/// <summary>Parsed contents of a stplug-in lua file.
/// <para>
/// <paramref name="Entries"/> is what the lua ACTIVELY declares. <paramref name="DisabledEntries"/> are
/// ids whose addappid line exists but is commented out. Switched off from the Builds page. They're kept
/// out of Entries so the install-time before/after diff still means "what this lua unlocks", but the
/// Builds page needs them to keep showing a switched-off depot (otherwise disabling one would make its
/// row vanish from "In lua", taking the switch with it).
/// </para>
/// </summary>
public record LuaContents(
    long BaseAppId,
    IReadOnlyList<LuaEntry> Entries,
    IReadOnlyDictionary<long, string> ActivePins,
    IReadOnlyDictionary<long, string> CommentedPins,
    IReadOnlyList<LuaEntry> DisabledEntries,
    IReadOnlyList<RestrictedCall>? RestrictedCalls = null)
{
    /// <summary>LT-UNLOCK-011/012: restricted/unknown calls (setAppTicket, setlegacycdkey,
    /// unknowns…), metadata only. Empty when the file carries none.</summary>
    public IReadOnlyList<RestrictedCall> Restricted { get; } = RestrictedCalls ?? [];

    public int DepotCount => Entries.Count(e => e.HasKey);
    public int DlcCount => Entries.Count(e => !e.HasKey && e.Id != BaseAppId);

    /// <summary>True when this lua pins at least one depot to a fixed manifest, i.e. it's locked to a
    /// specific build rather than tracking whatever Steam ships.</summary>
    public bool HasActivePins => ActivePins.Count > 0;
}
