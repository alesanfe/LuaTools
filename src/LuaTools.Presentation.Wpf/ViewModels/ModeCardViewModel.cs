using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;


/// <summary>One card on the Mode page. A single unlocker backend's name, status, and action button.</summary>
public partial class ModeCardViewModel(UnlockerMode mode, string title, string description) : ObservableObject
{
    public UnlockerMode Mode { get; } = mode;
    public string Title { get; } = title;
    public string Description { get; } = description;

    [ObservableProperty] private string _statusText = Resources.Strings.Mode_Checking;
    [ObservableProperty] private string _buttonText = Resources.Strings.Mode_Btn_Install;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowActionButton))]
    private bool _isActive;

    /// <summary>
    /// Custom has nothing to install, update or reinstall, so once it's the active mode there is no
    /// action left to offer and the button is hidden. The ACTIVE badge already says it's selected.
    /// Every other card always has something to do (install, update, or switch to it).
    /// </summary>
    public bool ShowActionButton => !(Mode == UnlockerMode.Custom && IsActive);

    /// <summary>Our own fork is the steer-here option.</summary>
    public bool IsRecommended => Mode == UnlockerMode.Bst;

    /// <summary>OST is the nightly channel, so it carries the amber warning.</summary>
    public bool IsExperimental => Mode == UnlockerMode.Ost;

    /// <summary>Both OpenSteamTool-derived builds carry native CloudRedirect support.</summary>
    public bool SupportsCloudRedirect => Mode is UnlockerMode.Ost or UnlockerMode.Bst;

    /// <summary>MODE-004: comparison line — channel, CloudRedirect, update model — so the three
    /// cards can be told apart without knowing the project names.</summary>
    public string CompareLine => Mode switch
    {
        UnlockerMode.Bst => Resources.Strings.Mode_Cmp_Bst,
        UnlockerMode.Ost => Resources.Strings.Mode_Cmp_Ost,
        _ => Resources.Strings.Mode_Cmp_Custom,
    };

    /// <summary>Same attributes as chips — one scannable pill per fact instead of one wrapped line.</summary>
    public string[] CompareChips => CompareLine.Split(" · ");
}
