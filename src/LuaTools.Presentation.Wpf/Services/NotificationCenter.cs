using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Health;


namespace LuaTools.Presentation.Services;

/// <summary>
/// LT-UI-002: the notification center — a retained, session-scoped feed of everything
/// <see cref="ToastService"/> shows. Toasts disappear; this list keeps them (cap 100,
/// newest first) with an unread counter for the nav badge.
/// </summary>
public sealed partial class NotificationCenter : ObservableObject, IHealthEventSource
{
    private const int Cap = 100;
    private readonly IUiMarshaller _ui;
    private readonly Application.Abstractions.IClock _clock;

    public NotificationCenter(IUiMarshaller? ui = null, Application.Abstractions.IClock? clock = null)
    {
        _ui = ui ?? new Platform.WpfUiMarshaller();
        _clock = clock ?? new Infrastructure.Time.SystemClock();
    }

    /// <summary>Newest first. Bound straight to the page's ItemsControl.</summary>
    public ObservableCollection<AppNotification> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnread))]
    private int _unreadCount;

    public bool HasUnread => UnreadCount > 0;

    /// <summary>Record an event. Marshals to the UI thread when called off it.</summary>
    public void Push(string title, string message, bool isError = false)
    {
        void Add()
        {
            Items.Insert(0, new AppNotification(title, message, isError, _clock.Now));
            while (Items.Count > Cap) Items.RemoveAt(Items.Count - 1);
            UnreadCount++;
        }
        if (_ui.CheckAccess) Add(); else _ui.Post(Add);
    }

    /// <summary>DEBT-001: newest error notifications as presentation-neutral health events.</summary>
    public IReadOnlyList<HealthEvent> RecentErrors(int max)
    {
        if (max <= 0) return [];
        return _ui.Invoke(() => Items
            .Where(n => n.IsError)
            .Take(max)
            .Select(n => new HealthEvent("notification", n.Title, n.Message, n.At))
            .ToList());
    }

    /// <summary>Called when the notifications page is opened — the badge clears.</summary>
    public void MarkAllRead() => UnreadCount = 0;

    /// <summary>Wipe the feed (user action).</summary>
    public void Clear()
    {
        Items.Clear();
        UnreadCount = 0;
    }
}
