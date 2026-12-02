using CommunityToolkit.Mvvm.ComponentModel;
using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Downloads;


/// <summary>DOW-001: shared state→visual mapping for queue and history rows. The glyph is the
/// WPF-UI SymbolRegular NAME bound as a string (binding EnumConverter resolves it), so this
/// service type stays free of UI-framework references.</summary>
internal static class DownloadStatusVisual
{
    public static string Glyph(DownloadStatus s) => s switch
    {
        DownloadStatus.Queued => "Clock24",
        DownloadStatus.Downloading => "ArrowDownload24",
        DownloadStatus.AwaitingConfirmation => "QuestionCircle24",
        DownloadStatus.Installing => "FolderArrowUp24",
        DownloadStatus.Paused => "Pause24",
        DownloadStatus.Verifying => "ShieldCheckmark24",
        DownloadStatus.Retrying => "ArrowClockwise24",
        DownloadStatus.Completed => "CheckmarkCircle24",
        DownloadStatus.Failed => "ErrorCircle24",
        _ => "DismissCircle24",
    };

    /// <summary>Semantic color token per state ("info", "warning", "muted", …) — the WPF
    /// layer resolves it to a theme brush via <c>SemanticColors</c>, so status text follows
    /// light/dark swaps. Kept as plain strings: this type stays free of UI-framework refs.</summary>
    public static string Color(DownloadStatus s) => s switch
    {
        DownloadStatus.Downloading => "info",
        DownloadStatus.AwaitingConfirmation => "warning",
        DownloadStatus.Installing => "accent",
        DownloadStatus.Verifying => "info",
        DownloadStatus.Retrying => "warning",
        DownloadStatus.Completed => "success",
        DownloadStatus.Failed => "danger",
        _ => "muted", // Cancelled, Queued, Paused
    };
}
