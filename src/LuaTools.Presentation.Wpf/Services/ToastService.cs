using System.Windows;
using System.Windows.Controls;
using Wpf.Ui;
using Wpf.Ui.Controls;

namespace LuaTools.Presentation.Services;

/// <summary>
/// App-wide bottom-right toast feedback. Thin wrapper over Wpf.Ui's SnackbarService. The presenter
/// is attached once from MainWindow (see App.OnStartup). Safe to call from any thread.
/// </summary>
public class ToastService : IToastService
{
    private readonly SnackbarService _snackbar = new();
    private readonly LuaTools.Application.Abstractions.IUiMarshaller _ui;
    private SnackbarPresenter? _presenter;

    private readonly NotificationCenter? _center;

    public ToastService(LuaTools.Application.Abstractions.IUiMarshaller? uiMarshaller = null,
        NotificationCenter? center = null)
    {
        _ui = uiMarshaller ?? new Services.Platform.WpfUiMarshaller();
        _center = center;
    }

    /// <summary>Wire the presenter that hosts the toasts (called once after the window is built).</summary>
    public void Attach(SnackbarPresenter presenter)
    {
        _presenter = presenter;
        _snackbar.SetSnackbarPresenter(presenter);
    }

    /// <summary>Show a transient toast (auto-dismiss). Marshals to the UI thread; no-ops if unattached.</summary>
    public void Show(string title, string message, bool error = false)
    {
        if (!_ui.IsAvailable) return;

        void Post()
        {
            // Startup can legitimately raise warnings before MainWindow exists (compatibility
            // preflight is one). The feed above still keeps them; the transient toast waits for
            // a presenter rather than taking the whole application down.
            if (_presenter is null) return;
            _snackbar.Show(
                title, message,
                error ? ControlAppearance.Caution : ControlAppearance.Secondary,
                null,
                TimeSpan.FromSeconds(3));
            AnnounceToScreenReader(title, message);
        }

        _ui.Invoke(Post);
        _center?.Push(title, message, error); // LT-UI-002: toast is transient, the feed keeps it
    }

    /// <summary>
    /// UI-007: persistent error toast with a "Copy details" button — for failures the user may want
    /// to keep or report, instead of a 3-second flash they can't re-read. The copy carries
    /// title + message + details, so support gets the whole context in one paste.
    /// </summary>
    public void ShowError(string title, string message, string? details = null)
    {
        var copyText = string.IsNullOrWhiteSpace(details) ? $"{title}\n{message}" : $"{title}\n{message}\n{details}";
        ShowAction(title, message, Resources.Strings.Common_CopyDetails,
            () => Services.Platform.ClipboardHelper.CopyToClipboard(copyText), error: true);
    }

    /// <summary>
    /// UX-ERR-001: exception-aware error toast. Classifies the failure
    /// (<see cref="LuaTools.Presentation.Errors.ErrorClassifier"/>) into a localized,
    /// actionable message; with <paramref name="retry"/> the toast offers a Retry
    /// button, otherwise it falls back to the Copy-details affordance carrying the
    /// full exception for support.
    /// </summary>
    public void ShowError(string title, Exception ex, Action? retry = null)
    {
        var kind = Presentation.Errors.ErrorClassifier.Classify(ex);
        var message = kind switch
        {
            Presentation.Errors.AppErrorKind.Network => Resources.Strings.Err_Network,
            Presentation.Errors.AppErrorKind.Auth => Resources.Strings.Err_Auth,
            Presentation.Errors.AppErrorKind.Validation => Resources.Strings.Err_Validation,
            Presentation.Errors.AppErrorKind.Io => Resources.Strings.Err_Io,
            Presentation.Errors.AppErrorKind.Cancelled => Resources.Strings.Err_Cancelled,
            _ => Resources.Strings.Err_Unknown,
        };
        if (retry is not null)
            ShowAction(title, message, Resources.Strings.Common_Retry, retry, error: true);
        else
            ShowError(title, message, Presentation.Errors.ErrorClassifier.Detail(ex));
    }

    /// <summary>
    /// Show a PERSISTENT toast with an action button (no auto-dismiss; user-closable). Used for the
    /// "update ready" prompt: the action runs <paramref name="onAction"/> (e.g. restart).
    /// </summary>
    public void ShowAction(string title, string message, string actionLabel, Action onAction, bool error = false)
    {
        _center?.Push(title, message, error);
        if (!_ui.IsAvailable) return;

        void Post()
        {
            if (_presenter is null) return;
            var bar = new Snackbar(_presenter)
            {
                Title = title,
                Appearance = error ? ControlAppearance.Caution : ControlAppearance.Secondary,
                Icon = new SymbolIcon(SymbolRegular.ArrowSync24),
                // No "infinite" sentinel exists: Timeout is how long it's VISIBLE (Zero = dismiss
                // instantly), so use a very large value to effectively persist until acted on / closed.
                Timeout = TimeSpan.FromDays(1),
                IsCloseButtonEnabled = true,
            };

            // Build the body: message + a real action button we fully control (TemplateButtonCommand
            // is read-only in this Wpf.Ui version, and its label isn't settable, so use our own button).
            var actionBtn = new Wpf.Ui.Controls.Button
            {
                Content = actionLabel,
                Appearance = ControlAppearance.Primary,
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            // The action (restart) tears down the app anyway; the close button handles manual dismiss.
            actionBtn.Click += (_, _) => onAction();

            bar.Content = new StackPanel
            {
                Children =
                {
                    new System.Windows.Controls.TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                    actionBtn,
                },
            };
            bar.Show();
            AnnounceToScreenReader(title, message);
        }

        _ui.Invoke(Post);
    }

    /// <summary>
    /// A11Y: fire a real UIA Notification for the toast — the channel Narrator/NVDA
    /// actually listen on. Verified end-to-end by
    /// GuiE2ETests.A11y_Toast_Raises_LiveRegion_Event (native UIA-COM subscriber):
    /// LiveSetting on the presenter never produces a LiveRegionChanged event for a
    /// content swap (the generic WPF peer doesn't raise it), so the explicit
    /// RaiseNotificationEvent below is the working announcement path.
    /// </summary>
    private void AnnounceToScreenReader(string title, string message)
    {
        if (_presenter is null) return;
        // The wpf-ui SnackbarPresenter returns null from peer creation (decorative
        // container) — that null peer is why a first attempt here fired nothing. Raise
        // on the owning window instead: WindowAutomationPeer always exists, and Narrator
        // reads the Notification's display string regardless of which element raised it.
        var window = System.Windows.Window.GetWindow(_presenter);
        var peer = window is null ? null
            : System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(window);
        if (peer is null) return;

        peer.RaiseNotificationEvent(
            System.Windows.Automation.AutomationNotificationKind.ItemAdded,
            System.Windows.Automation.AutomationNotificationProcessing.ImportantMostRecent,
            $"{title}. {message}",
            activityId: Guid.NewGuid().ToString("N"));
    }
}
