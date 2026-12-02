using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using Microsoft.Win32;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;


/// <summary>
/// One depot/DLC row in the Builds page's breakdown. Title = name or "Depot"; Meta = id · size · os ·
/// lang. ManifestId is this lua's ACTIVE pin, CommentedManifestId a pin that exists but was commented
/// out by "Auto Update Apps", and PublicManifestId what Steam currently ships.
/// </summary>
public record DepotRow(
    long Id, string Title, string Meta, bool IsDlc, bool IsShared, string SteamDbUrl,
    string? ManifestId, string? CommentedManifestId, string? PublicManifestId,
    bool IsInLua = false, bool IsEnabled = false, bool CanToggle = false, bool IsBaseApp = false)
{
    /// <summary>Locked = this lua pins the depot to a fixed manifest (an ACTIVE setManifestid).</summary>
    public bool IsLocked => ManifestId is not null;

    /// <summary>
    /// The lock switch needs a setManifestid line to comment in/out. Without one there's nothing to
    /// toggle. We'd have to invent a manifest id, which is not something to guess at.
    /// </summary>
    public bool CanLock => CanToggle && (ManifestId is not null || CommentedManifestId is not null);

    /// <summary>The enable switch is offered for anything the lua declares, except the base app. Turning
    /// THAT off doesn't disable a depot, it breaks the whole file.</summary>
    public bool CanEnable => CanToggle && !IsBaseApp;

    /// <summary>
    /// The id whose lua lines the switches rewrite. Usually <see cref="Id"/>, but for a DLC the lua
    /// declares the DLC APP id rather than the depot id, and that's the line that has to change.
    /// </summary>
    public long ToggleId { get; init; }

    /// <summary>Depot size in bytes (0 for DLC entitlements with no depot of their own). Kept as a
    /// number, not just baked into <see cref="Meta"/>, so a download selection can be totalled.</summary>
    public long Size { get; init; }

    /// <summary>Raw oslist from Steam ("windows", "macos", "linux"), or null when undeclared. Kept
    /// separate from the prettified copy inside <see cref="Meta"/> so it can be matched on.</summary>
    public string? Os { get; init; }

    /// <summary>Raw Steam language code ("english", "schinese", ...), null for language-neutral content.
    /// Separate from <see cref="Meta"/> for the same reason as <see cref="Os"/>: it is matched on, not
    /// just displayed.</summary>
    public string? Language { get; init; }

    /// <summary>Owning app for a shared redistributable depot, else null. See ContentDepot.FromAppId.</summary>
    public long? FromAppId { get; init; }

    /// <summary>
    /// Size in bytes from this depot's <c>setManifestid(id, "gid", size)</c> line, or 0 when the lua
    /// omits it. Kept separate from <see cref="Size"/> (which is app info's) because the two describe
    /// DIFFERENT builds: this one matches the manifest the lua pins, app info's matches whatever the
    /// public branch ships today.
    /// </summary>
    public long LuaSize { get; init; }

    /// <summary>
    /// Free-text match for the depot search box: name, depot id, DLC app id, manifest ids, and the
    /// literal type words "DLC"/"SHARED". <see cref="Meta"/> already carries id · size · os · language,
    /// so searching it covers platform and size too; <see cref="ToggleId"/> is checked separately because
    /// a DLC's app id never appears in Meta.
    /// </summary>
    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        string q = query.Trim();

        bool Has(string? s) => s is not null && s.Contains(q, StringComparison.OrdinalIgnoreCase);

        return Has(Title)
            || Has(Meta)
            || Has(Id.ToString(CultureInfo.InvariantCulture))
            || Has(ToggleId.ToString(CultureInfo.InvariantCulture))
            || Has(ManifestId)
            || Has(CommentedManifestId)
            || (IsDlc && Has("DLC"))
            || (IsShared && Has(Resources.Strings.Confirm_Shared));
    }

    /// <summary>The manifest line under the title, or null when this row has no pin at all.</summary>
    public string? ManifestLabel
    {
        get
        {
            if (ManifestId is not null)
                return string.Format(Resources.Strings.Builds_Manifest, ManifestId);
            if (CommentedManifestId is not null)
                return string.Format(Resources.Strings.Builds_Manifest, CommentedManifestId) +
                       "  ·  " + Resources.Strings.Builds_PinDisabled;
            return null;
        }
    }

    public bool HasManifest => ManifestLabel is not null;

    /// <summary>Greyed out when the pin exists but isn't in force (commented out).</summary>
    public bool IsPinActive => ManifestId is not null;

    /// <summary>Shown only when this lua is pinned to something OTHER than what Steam ships now.
    /// That's the whole point of picking an older build, so it's worth calling out.</summary>
    public string? OutdatedLabel =>
        ManifestId is not null && PublicManifestId is not null && !string.Equals(ManifestId, PublicManifestId)
            ? string.Format(Resources.Strings.Builds_ManifestLatest, PublicManifestId)
            : null;

    public bool IsOutdated => OutdatedLabel is not null;
}
