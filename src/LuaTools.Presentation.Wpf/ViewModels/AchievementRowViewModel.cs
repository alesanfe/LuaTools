using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Infrastructure.GameData;

namespace LuaTools.Presentation.ViewModels;

/// <summary>One achievement row. Tracks its own unsaved change against what was loaded.</summary>
public partial class AchievementRowViewModel : ObservableObject
{
    public AchievementInfo Info { get; }
    public AchievementSetViewModel Set { get; }
    private bool _original;

    public AchievementRowViewModel(AchievementInfo info, AchievementSetViewModel set)
    {
        Info = info;
        Set = set;
        set.Rows.Add(this);
        _original = _unlocked = info.Unlocked;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(IconPath), nameof(ShowProgress))]
    private bool _unlocked;

    /// <summary>Steam's progress bar, on every locked achievement that has one, including at 0 ("0/10"), so
    /// collectible-style achievements read as such before they're started.</summary>
    public bool ShowProgress => !Unlocked && Info.Progress is not null;
    public double ProgressMin => Info.Progress?.Min ?? 0;
    public double ProgressMax => Info.Progress?.Max ?? 1;
    public double ProgressValue => Math.Clamp(Info.Progress?.Value ?? 0, ProgressMin, ProgressMax);
    public string? ProgressText => Info.Progress is { } p
        ? $"{ProgressValue.ToString("0.##", CultureInfo.CurrentCulture)}/{p.Max.ToString("0.##", CultureInfo.CurrentCulture)}"
        : null;

    [ObservableProperty][NotifyPropertyChangedFor(nameof(IconPath))] private string? _colorIcon;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(IconPath))] private string? _grayIcon;

    public bool IsDirty => Unlocked != _original;

    /// <summary>The achievement search: name, description or Steam's API name.</summary>
    public bool Matches(string query) =>
        string.IsNullOrWhiteSpace(query)
        || Info.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
        || Info.Description.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
        || Info.ApiName.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Gray until unlocked, like Steam, falling back to whichever icon exists.</summary>
    public string? IconPath => Unlocked ? ColorIcon ?? GrayIcon : GrayIcon ?? ColorIcon;

    /// <summary>Protected ones belong to the game; Steam rejects client writes to them.</summary>
    public bool CanToggle => !Info.Protected;

    public string? UnlockedText => Info.UnlockedAt is { } at
        ? string.Format(Resources.Strings.GameTools_UnlockedAt, at.LocalDateTime.ToString("g", CultureInfo.CurrentCulture))
        : null;

    /// <summary>After a live save the file may not be rewritten yet, so adopt the new state in place
    /// rather than re-reading something stale.</summary>
    public void Commit()
    {
        _original = Unlocked;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanToggle));
    }
}
