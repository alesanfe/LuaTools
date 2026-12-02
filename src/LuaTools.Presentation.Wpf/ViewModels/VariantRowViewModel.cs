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
/// One row in the build switcher, always a stored <see cref="LuaVariant"/>. There is no "unsaved
/// changes" row any more: live bytes matching no saved build or preset ARE the Default, captured by
/// <see cref="LuaVault.SyncDefaultFromLive"/> before this list is built.
/// </summary>
public partial class VariantRowViewModel : ObservableObject
{
    public LuaVariant Variant { get; }

    public string Hash => Variant.Hash;
    public string? BuildId => Variant.BuildId;

    /// <summary>True when this row is what Steam is using right now, including when the live lua is
    /// this variant plus an unsaved edit (see <see cref="HasPendingEdit"/>).</summary>
    [ObservableProperty] private bool _isActive;

    /// <summary>
    /// True when the live lua is this variant with changes that haven't been saved back to it. Without
    /// surfacing this, a build mid-edit is indistinguishable from a saved one and switching away
    /// discards the work silently. The header's "Save to &lt;build&gt;" button being the only hint.
    /// </summary>
    public bool HasPendingEdit { get; init; }

    public string Label => LuaVariantDisplay.Label(Variant);

    /// <summary>Sub-line: "8 depots · 3 DLC · Pinned" plus provenance and edit state when they apply.</summary>
    public string Meta
    {
        get
        {
            var parts = new List<string>
            {
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Meta_Depots, Variant.DepotCount, Variant.DlcCount),
                Variant.IsPinned ? Resources.Strings.Builds_Pinned : Resources.Strings.Builds_AutoUpdating,
            };
            if (!string.IsNullOrWhiteSpace(Variant.Source))
                parts.Add(string.Format(Resources.Strings.Builds_Source, Variant.Source));
            if (HasPendingEdit) parts.Add(Resources.Strings.Builds_Meta_Unsaved);
            return string.Join("  ·  ", parts);
        }
    }

    public VariantRowViewModel(LuaVariant variant) => Variant = variant;
}
