using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Navigation;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Domain.Downloads;
using LuaTools.Presentation.ViewModels;

namespace LuaTools.Presentation.Views;

public partial class FixesView : UserControl
{
    private readonly FixesViewModel _viewModel;

    public FixesView(FixesViewModel viewModel, ShortcutService shortcuts)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        // On a page change, jump the grid back to the top (the new page starts fresh).
        _viewModel.ScrollToTop = () => VisualTree.ScrollToTop(GameScroller);
        Loaded += (_, _) => _ = _viewModel.LoadAsync();

        // UX-KEY: page-scoped F5 refresh — only fires while this page is the active context.
        shortcuts.Register(new AppCommand("fixes.refresh", "Cmd_Refresh", Key.F5,
            Context: nameof(FixesView), Category: CommandCategory.View,
            CanExecute: () => _viewModel.RefreshCommand.CanExecute(null),
            Execute: () => _viewModel.RefreshCommand.ExecuteAsync(null)));
        // A11Y-001: Escape dismisses the detail flyout — wired in XAML via local:DismissOnEscape.

        // Markdig.Wpf wires each link's Click to this command (parameter = the URL). Open it in the
        // system browser. (It also sets NavigateUri; RequestNavigate is suppressed below so WPF doesn't
        // try to navigate the in-app content to the URL.)
        CommandBindings.Add(new CommandBinding(Markdig.Wpf.Commands.Hyperlink, OpenHyperlink));
        AddHandler(Hyperlink.RequestNavigateEvent, new RequestNavigateEventHandler((_, e) => e.Handled = true));
    }

    private static void OpenHyperlink(object sender, ExecutedRoutedEventArgs e)
    {
        Open(e.Parameter as string);
        e.Handled = true;
    }

    private static void Open(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try { SteamService.OpenUrl(url); } catch { /* bad/blocked URL. Ignore */ }
    }

    // MarkdownViewer hosts its own (non-scrolling) FlowDocumentScrollViewer that swallows the mouse
    // wheel, so the flyout's outer ScrollViewer never sees it. Re-raise the wheel event up the tree
    // so the parent scrolls when the pointer is over the markdown text.
    private void Markdown_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not UIElement el) return;
        e.Handled = true;
        el.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = MouseWheelEvent,
            Source = sender,
        });
    }

}
