using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Presentation.Services;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Infrastructure.FileSystem;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Sources;
using LuaTools.Application.Abstractions;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public sealed partial class AddViewModel : ObservableObject, IDisposable
{
    // ── Helpers ─────────────────────────────────────────────────────

    private void ResetResults()
    {
        Sources.Clear();
        SourcesLoaded = false;
        DlcInfo = null;
        DlcDepots.Clear();
        Error = null;
        LastDownload = null;
        HasFixBanner = false;
        FixBannerText = "";
        _fastFetchSource = null;
        SearchReturnedEmpty = false;
        NoResultsLabel = null;
    }

    /// <summary>
    /// Extract an appid from a Steam/SteamDB store URL (…/app/&lt;id&gt;), or from a bare number of 5+
    /// digits. Short numbers go through normal title search instead. Game titles like "007", "500"
    /// or "1942" are numbers too. Tradeoff: very old games with short appids (e.g. 500 = Left 4 Dead)
    /// won't auto-resolve from a bare number and must be searched or pasted as a URL.
    /// </summary>
    private static string? ExtractAppId(string input)
    {
        string trimmed = input.Trim();
        if (BareAppIdRegex.IsMatch(trimmed)) return trimmed;
        var m = AppUrlRegex.Match(trimmed);
        return m.Success ? m.Groups["appid"].Value : null;
    }
    public void Dispose()
    {
        _searchGate.Dispose();
        _detailsGate.Dispose();
        _confirmGate.Dispose();
    }
}
