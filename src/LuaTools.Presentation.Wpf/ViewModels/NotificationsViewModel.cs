using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;

namespace LuaTools.Presentation.ViewModels;

/// <summary>LT-UI-002: notifications page — thin shell over <see cref="NotificationCenter"/>.</summary>
public sealed partial class NotificationsViewModel : ObservableObject
{
    private readonly NotificationCenter _center;

    public NotificationsViewModel(NotificationCenter center)
    {
        _center = center;
        _center.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(NotificationCenter.UnreadCount) or nameof(NotificationCenter.Items))
                OnPropertyChanged(nameof(IsEmpty));
        };
        _center.Items.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IsEmpty));
    }

    public NotificationCenter Center => _center;
    public bool IsEmpty => _center.Items.Count == 0;

    /// <summary>The page calls this on open — the badge reads "seen".</summary>
    public void OnOpened() => _center.MarkAllRead();

    [RelayCommand]
    private void ClearAll() => _center.Clear();
}
