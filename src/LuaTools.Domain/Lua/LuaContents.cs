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
    IReadOnlyList<RestrictedCall>? RestrictedCalls = null,
    IReadOnlyDictionary<long, ulong>? DepotTokens = null,
    IReadOnlyDictionary<long, ulong>? StatOverrides = null,
    IReadOnlyList<string>? ETicketEndpoints = null,
    IReadOnlyList<LuaKernelIssue>? KernelIssues = null)
{
    /// <summary>LT-UNLOCK-017: lines the kernel will silently ignore (dead tokens/stats),
    /// detected with kernel-exact rules. Empty when every kernel-applied line is valid.</summary>
    public IReadOnlyList<LuaKernelIssue> KernelIssues { get; } = KernelIssues ?? [];

    /// <summary>LT-UNLOCK-017: depot access tokens (addtoken) the kernel WILL apply — only
    /// kernel-valid lines land here; dead lines are reported by LuaKernelValidator instead.
    /// Tokens are delivery metadata published openly in vault luas, not user credentials.</summary>
    public IReadOnlyDictionary<long, ulong> DepotTokens { get; } = DepotTokens ?? new Dictionary<long, ulong>();

    /// <summary>LT-UNLOCK-017: per-app stats steamid overrides (setStat), same kernel-valid rule.</summary>
    public IReadOnlyDictionary<long, ulong> StatOverrides { get; } = StatOverrides ?? new Dictionary<long, ulong>();

    /// <summary>LT-UNLOCK-017: eticket endpoints configured via setETicketUrl. Configuration
    /// data only — parsing a URL neither extracts nor applies any ticket material.</summary>
    public IReadOnlyList<string> ETicketEndpoints { get; } = ETicketEndpoints ?? [];

    /// <summary>LT-UNLOCK-011/012: restricted/unknown calls (setAppTicket, setlegacycdkey,
    /// unknowns…), metadata only. Empty when the file carries none.</summary>
    public IReadOnlyList<RestrictedCall> Restricted { get; } = RestrictedCalls ?? [];

    public int DepotCount => Entries.Count(e => e.HasKey);
    public int DlcCount => Entries.Count(e => !e.HasKey && e.Id != BaseAppId);

    /// <summary>True when this lua pins at least one depot to a fixed manifest, i.e. it's locked to a
    /// specific build rather than tracking whatever Steam ships.</summary>
    public bool HasActivePins => ActivePins.Count > 0;
}
