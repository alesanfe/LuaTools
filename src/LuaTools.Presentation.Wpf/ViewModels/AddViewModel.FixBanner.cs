using System.Globalization;
using CommunityToolkit.Mvvm.Input;

namespace LuaTools.Presentation.ViewModels;

public sealed partial class AddViewModel
{
    // ── PR40: post-fetch "this game has fixes" banner ────────────────

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private bool _hasFixBanner;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string _fixBannerText = "";

    private long _fixBannerAppId;

    /// <summary>Set by App: navigate to the Fixes page with this appid already unfolded
    /// (the same route luatools://fix/ takes).</summary>
    public Action<long>? OpenFixesForGame { get; set; }

    /// <summary>
    /// Post-fetch fix lookup (upstream PR40). Runs ALONGSIDE the source check, never before it:
    /// whether a fix exists has no bearing on fetching manifests, so a Fetch is never held up by
    /// it. A result landing after the user moved on is dropped (stale guard). Games only — a DLC's
    /// fetch is about its depots, and a fix belongs to the base game. API unreachable means no
    /// banner, never an error.
    /// </summary>
    private void CheckFixesAfterFetch(long appId, object detailsSnapshot)
    {
        if (_catalog is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var listings = await _catalog.GetListingsAsync(CancellationToken.None).ConfigureAwait(false);
                // Stale-result guard: the user picked another game meanwhile — dropping the banner
                // beats advertising the previous game's fixes (PERF-003 pattern).
                if (!ReferenceEquals(Details, detailsSnapshot)) return;
                var game = listings?.Games.FirstOrDefault(g =>
                    string.Equals(g.AppId, appId.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
                if (game is null || game.FixCount <= 0)
                {
                    _ui.Invoke(() => { HasFixBanner = false; FixBannerText = ""; });
                    return;
                }

                string tags = string.Join(", ", game.Tags.Select(t => t.Name).Where(n => !string.IsNullOrWhiteSpace(n)));
                string text = string.IsNullOrEmpty(tags)
                    ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Add_Fix_Available, game.FixCount)
                    : string.Format(CultureInfo.CurrentCulture, Resources.Strings.Add_Fix_Available_Tags, game.FixCount, tags);
                _ui.Invoke(() =>
                {
                    if (!ReferenceEquals(Details, detailsSnapshot)) return; // re-check on the UI thread
                    FixBannerText = text;
                    _fixBannerAppId = appId;
                    HasFixBanner = true;
                });
            }
            catch { /* unreachable API = no banner, never an error */ }
        });
    }

    [RelayCommand]
    private void OpenFixBanner() => OpenFixesForGame?.Invoke(_fixBannerAppId);
}
