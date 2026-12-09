using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace LuaTools.Presentation.ViewModels;

/// <summary>One section of the achievement list: the base game, or one DLC's set (schema <c>groups</c>).</summary>
public partial class AchievementSetViewModel(string title) : ObservableObject
{
    public string Title { get; } = title;
    public IList<AchievementRowViewModel> Rows { get; } = [];

    /// <summary>"12/27": unlocked out of total, counting unsaved toggles.</summary>
    public string Summary => $"{Rows.Count(r => r.Unlocked)}/{Rows.Count}";

    public void Refresh() => OnPropertyChanged(nameof(Summary));

    /// <summary>Click the header to fold the section, like the Depots page's depot sections.</summary>
    [ObservableProperty][NotifyPropertyChangedFor(nameof(ToggleLabel))] private bool _isExpanded = true;
    public string ToggleLabel => $"{(IsExpanded ? "▾" : "▸")} {Title}";

    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
}
