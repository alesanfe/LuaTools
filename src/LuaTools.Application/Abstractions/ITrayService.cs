namespace LuaTools.Application.Abstractions;

/// <summary>
/// PORT-001: the system-tray surface the app exposes, behind a seam. `MainWindow` implements it
/// in the WPF layer; headless hosts get <see cref="NullTrayService"/>. Callers never see
/// <c>System.Windows.Forms.NotifyIcon</c>.
/// </summary>
public interface ITrayService
{
    /// <summary>Bring the main window back from the tray (double-click / "Open" / settings toggle).</summary>
    void Restore();

    /// <summary>Tray-only mode: icon visible, window stays hidden (silent-install launches).</summary>
    void ShowIcon();

    /// <summary>Balloon notification from the tray icon (silent install outcome).</summary>
    void Notify(string message, bool error);
}

