using System.Text.Json.Serialization;

namespace LuaTools.Domain.Downloads;


/// <summary>
/// The legal transitions of <see cref="DownloadStatus"/>. Terminal states have no outgoing
/// edges — a finished item is never reanimated; Retry enqueues a NEW item instead.
/// </summary>
public static class DownloadStateMachine
{
    private static readonly Dictionary<DownloadStatus, DownloadStatus[]> Legal = new()
    {
        [DownloadStatus.Queued] =
            [DownloadStatus.Downloading, DownloadStatus.Cancelled, DownloadStatus.Failed],
        [DownloadStatus.Downloading] =
            [DownloadStatus.AwaitingConfirmation, DownloadStatus.Installing, DownloadStatus.Paused,
             DownloadStatus.Verifying, DownloadStatus.Retrying,
             DownloadStatus.Failed, DownloadStatus.Cancelled],
        // DOW-008: a retryable failure parks here for its backoff window, then goes back to
        // Queued. The item never becomes terminal until the last attempt is spent — that's
        // why Retrying isn't just Failed-with-a-timer.
        [DownloadStatus.Retrying] =
            [DownloadStatus.Queued, DownloadStatus.Failed, DownloadStatus.Cancelled],
        [DownloadStatus.AwaitingConfirmation] =
            [DownloadStatus.Installing, DownloadStatus.Failed, DownloadStatus.Cancelled],
        [DownloadStatus.Verifying] =
            [DownloadStatus.Downloading, DownloadStatus.Paused,
             DownloadStatus.Failed, DownloadStatus.Cancelled],
        [DownloadStatus.Paused] =
            [DownloadStatus.Queued, DownloadStatus.Cancelled],
        [DownloadStatus.Installing] =
            [DownloadStatus.Completed, DownloadStatus.Failed, DownloadStatus.Cancelled],
        // Completed / Failed / Cancelled: terminal — deliberately absent from the table.
    };

    public static bool IsLegal(DownloadStatus from, DownloadStatus to) =>
        from == to || (Legal.TryGetValue(from, out var next) && next.Contains(to));
}
