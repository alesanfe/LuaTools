namespace LuaTools.Domain.Downloads;

public enum DownloadStatus
{
    Queued,
    Downloading,
    /// <summary>Downloaded, waiting on the user's overwrite confirmation. Holds no concurrency slot.</summary>
    AwaitingConfirmation,
    Installing,
    /// <summary>Depot download only: the user paused it. Not terminal - Resume picks it back up.</summary>
    Paused,
    /// <summary>Depot download only: re-hashing on-disk chunks after a resume, before bytes move again.</summary>
    Verifying,
    /// <summary>DOW-008: a retryable failure parked in a bounded backoff wait before re-queueing itself.</summary>
    Retrying,
    Completed,
    Failed,
    Cancelled,
}
