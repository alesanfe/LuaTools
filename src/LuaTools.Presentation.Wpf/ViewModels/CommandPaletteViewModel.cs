using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Resources;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;

/// <summary>
/// Command palette state (UX-KEY-020): fuzzy-filters the shortcut registry, keeps
/// keyboard selection, executes the highlighted command, and groups results for
/// display. Hosted as an overlay by MainWindow — no popup, same pattern as
/// Onboarding/ConfirmOverlay so it inherits Mica + theme tokens.
/// </summary>
public partial class CommandPaletteViewModel : ObservableObject
{
    private readonly ShortcutService _shortcuts;

    public CommandPaletteViewModel(ShortcutService shortcuts) => _shortcuts = shortcuts;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _query = string.Empty;
    [ObservableProperty] private int _selectedIndex;

    /// <summary>Filtered results for the current query + active context.</summary>
    public ObservableCollection<PaletteItem> Results { get; } = [];

#pragma warning disable S2325 // Bound in CommandPalette.xaml — must stay an instance member.
    public string Placeholder => Strings.CmdPalette_Search;
    public string EmptyLabel => Strings.CmdPalette_NoResults;
#pragma warning restore S2325

    public void Open()
    {
        Query = string.Empty;
        SelectedIndex = 0;
        RefreshResults();
        IsOpen = true;
    }

    public void Close() => IsOpen = false;

    partial void OnQueryChanged(string value) => RefreshResults();

    private void RefreshResults()
    {
        var context = _shortcuts.ActiveContext;
        var scored = _shortcuts.PaletteCommands(context)
            .Select(c => (Command: c, Score: Score(c, Query)))
            .Where(x => x.Score >= 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Command.NameKey, StringComparer.Ordinal)
            .Select(x => new PaletteItem
            {
                Command = x.Command,
                DisplayName = Strings.Get(x.Command.NameKey),
            })
            .ToList();

        Results.Clear();
        foreach (var item in scored) Results.Add(item);
        SelectedIndex = 0;
    }

    /// <summary>Subsequence fuzzy match: every query char must appear in order in
    /// name+id+gesture. Returns a score (higher = better); -1 = no match.</summary>
    internal static int Score(AppCommand command, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return 0;
        var hay = $"{command.NameKey} {command.Id} {command.GestureText}";
        var qi = 0;
        var score = 0;
        var lastHit = -1;
        for (var hi = 0; hi < hay.Length && qi < query.Length; hi++)
        {
            if (char.ToLowerInvariant(hay[hi]) != char.ToLowerInvariant(query[qi])) continue;
            score += hi == lastHit + 1 ? 3 : 1; // consecutive hits score higher
            lastHit = hi;
            qi++;
        }
        return qi == query.Length ? score : -1;
    }

    public void MoveSelection(int delta)
    {
        if (Results.Count == 0) return;
        SelectedIndex = (SelectedIndex + delta + Results.Count) % Results.Count;
    }

    [RelayCommand]
    private async Task ExecuteSelectedAsync()
    {
        if (SelectedIndex < 0 || SelectedIndex >= Results.Count) return;
        var item = Results[SelectedIndex];
        if (!item.IsEnabled) return;
        Close();
        if (item.Command.Execute is not null) await item.Command.Execute();
    }
}
