using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Infrastructure.Platform;

namespace LuaTools.Presentation.ViewModels;


/// <summary>Bindable wrapper around a <see cref="LaunchOption"/>. The model is a plain POCO because it
/// also gets serialized into the launch-option edit store.</summary>
public partial class LaunchEntryViewModel : ObservableObject
{
    public string Index { get; set; }
    public string SourceIndex { get; set; }

    [ObservableProperty][NotifyPropertyChangedFor(nameof(Title))] private string _executable;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Subtitle))] private string _arguments;
    [ObservableProperty] private string _workingDir;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Title))] private string _description;
    [ObservableProperty] private string _type;
    [ObservableProperty][NotifyPropertyChangedFor(nameof(Subtitle))] private string _osList;
    [ObservableProperty] private string _osArch;
    [ObservableProperty] private string _betaKey;
    [ObservableProperty] private string _ownsDlc;

    /// <summary>List label: the description if Steam gave one, else the executable.</summary>
    public string Title => string.IsNullOrWhiteSpace(Description) ? Executable : Description;

    public string Subtitle => string.Join("  ·  ", new[]
    {
        string.IsNullOrWhiteSpace(Executable) ? null : Executable,
        string.IsNullOrWhiteSpace(Arguments) ? null : Arguments,
        string.IsNullOrWhiteSpace(OsList) ? null : OsList,
    }.Where(s => s is not null));

    public LaunchEntryViewModel(LaunchOption option)
    {
        Index = option.Index;
        SourceIndex = option.SourceIndex;
        _executable = option.Executable;
        _arguments = option.Arguments;
        _workingDir = option.WorkingDir;
        _description = option.Description;
        _type = option.Type;
        _osList = option.OsList;
        _osArch = option.OsArch;
        _betaKey = option.BetaKey;
        _ownsDlc = option.OwnsDlc;
    }

    public LaunchOption ToOption() => new()
    {
        Index = Index,
        SourceIndex = SourceIndex,
        Executable = Executable.Trim(),
        Arguments = Arguments.Trim(),
        WorkingDir = WorkingDir.Trim(),
        Description = Description.Trim(),
        Type = Type.Trim(),
        OsList = OsList.Trim(),
        OsArch = OsArch.Trim(),
        BetaKey = BetaKey.Trim(),
        OwnsDlc = OwnsDlc.Trim(),
    };
}
