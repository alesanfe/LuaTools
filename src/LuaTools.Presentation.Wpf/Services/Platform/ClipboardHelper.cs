namespace LuaTools.Presentation.Services.Platform;


/// <summary>WPF clipboard access kept in the presentation layer (Extracted from SteamService so the
/// platform service itself carries no <c>System.Windows</c> reference and can live below the UI).</summary>
public static class ClipboardHelper
{
    /// <summary>Put text on the clipboard. Returns false instead of throwing when it can't.</summary>
    /// <remarks>
    /// <c>Clipboard.SetText</c> throws <c>CLIPBRD_E_CANT_OPEN</c> when another process is holding the
    /// clipboard open — common with remote-desktop and clipboard-manager tools, and entirely outside our
    /// control. Copying an app id is never worth an unhandled exception, so failure is reported, not thrown.
    /// </remarks>
    public static bool CopyToClipboard(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        try { System.Windows.Clipboard.SetText(text); return true; }
        catch { return false; }
    }

    /// <summary>Read clipboard text; false when empty, non-text, or the clipboard is locked by
    /// another process. Same failure posture as <see cref="CopyToClipboard"/>.</summary>
    public static bool TryGetText([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? text)
    {
        try
        {
            text = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
            return !string.IsNullOrEmpty(text);
        }
        catch { text = null; return false; }
    }
}
