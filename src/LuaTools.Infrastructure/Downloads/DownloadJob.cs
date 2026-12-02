using LuaTools.Domain.Downloads;

namespace LuaTools.Infrastructure.Downloads;

/// <summary>
/// One unit of work handed to <see cref="DownloadQueue"/>.
/// </summary>
/// <remarks>
/// The queue is a pure scheduler. It knows nothing about Hubcap vs lua.tools vs signed R2 URLs, and
/// nothing about <c>LuaInstaller</c> or <c>SteamService</c>; all of that lives in the delegates, which
/// in practice are always built by <see cref="ManifestJobFactory"/>. That keeps the three formerly
/// duplicated download+install implementations (the Add page, the plugin add service and the HTTP
/// server) sharing exactly one code path.
///
/// Deliberate consequence of holding delegates: a job is NOT serializable, so nothing resumes across an
/// app restart. Only the completed-history <see cref="DownloadHistoryRecord"/> persists.
///
/// The delegates carry <see cref="DownloadItem"/> — the live UI row — which is why this record stays in
/// the presentation layer while the pure contract types (JobSpec, DownloadKind, JobResult,
/// DownloadedFile) live in LuaTools.Domain (layered split, BACKLOG §7).
/// </remarks>
public sealed record DownloadJob(
    DownloadKind Kind,

    /// <summary>
    /// Identity for duplicate suppression: "manifest:730", "dlc:12345", "denuvo:{fixId}:{slot}".
    /// Enqueuing a key that is already active returns the existing item instead of a second download.
    /// This is what replaces the old per-page <c>if (IsBusy) return;</c> gates.
    /// </summary>
    string DedupeKey,

    long AppId,
    string Title,
    string SubTitle,
    string? CoverPath,

    /// <summary>
    /// Fetch the bytes to a staged file. Runs on a background thread.
    /// </summary>
    /// <remarks>
    /// Receives the live <see cref="DownloadItem"/> so a multi-step job (the depot downloader, which runs
    /// one child process per depot) can report which step it's on. Single-step jobs ignore it. Any
    /// observable property it touches must be set on the dispatcher.
    /// </remarks>
    Func<DownloadItem, IProgress<DownloadProgress>, CancellationToken, Task<DownloadedFile>> DownloadAsync,

    /// <summary>Consume the staged file (install into Steam). Runs serialized against other installs.</summary>
    Func<DownloadedFile, DownloadItem, CancellationToken, Task<JobResult>> InstallAsync,

    /// <summary>
    /// Optional gate between download and install; true proceeds, false discards the staged file.
    /// While this is awaited the item is <see cref="DownloadStatus.AwaitingConfirmation"/>. Nothing else
    /// waits on it: the queue has no concurrency cap, so an unanswered dialog cannot wedge anything.
    /// </summary>
    Func<DownloadedFile, DownloadItem, CancellationToken, Task<bool>>? ConfirmAsync = null,

    /// <summary>
    /// Fired on the dispatcher once the item reaches a terminal state: usage-badge refresh, install
    /// banner, plugin AddState mutation. Exceptions are swallowed so a bad continuation cannot kill
    /// the pump.
    /// </summary>
    Action<DownloadItem, JobResult?>? OnFinished = null,

    /// <summary>Target of the Downloads tab's "Review" / "Reveal" button (e.g. navigate to Add).</summary>
    Action? OnReveal = null,

    /// <summary>
    /// Where this job writes its output, for jobs that produce a folder rather than a staged file
    /// (depot downloads). Null for everything else.
    /// </summary>
    /// <remarks>
    /// Exists so a cancel can offer to delete what was written. The path is otherwise captured only
    /// inside the job's own closure, leaving nothing outside able to name it.
    /// </remarks>
    string? OutputPath = null,

    /// <summary>UX-001: where the bytes came from (source name / "lua.tools" / "github" / "depot").
    /// Persisted into history so a finished row can answer "what produced this file".</summary>
    string? Source = null,

    /// <summary>UX-001: integrity status as a stable key ("depot-hash" today), localized at display
    /// time. Null = no client-side verification ran — the UI shows nothing rather than claim any.</summary>
    string? Verification = null,

    /// <summary>REL-002: serializable description of this job so a restart can rebuild it via
    /// <see cref="ManifestJobFactory.RebuildJob"/>. Null on jobs the caller never meant to persist.</summary>
    JobSpec? Spec = null,

    /// <summary>
    /// LT-QUEUE-005: dedupe keys of jobs that must settle <see cref="DownloadStatus.Completed"/>
    /// before this one may start (the queue's operation graph). Semantics, chosen deliberately:
    /// <list type="bullet">
    /// <item>dep still queued/running → this item stays Queued (it is retried on every settle kick);</item>
    /// <item>dep settled Failed/Cancelled → this item is cancelled with an honest "dependency did not
    /// complete" message (a failed prerequisite must never silently run dependents);</item>
    /// <item>dep absent from the queue → satisfied. Edges order work the queue can see; they are not a
    /// proof something ran earlier — a dep that finished and auto-dismissed counts as done.</item>
    /// </list>
    /// A cycle (self or transitive) fails the item at enqueue instead of parking it forever.
    /// </summary>
    IReadOnlyList<string>? DependsOn = null);
