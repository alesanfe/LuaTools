using System.Text.Json.Serialization;

namespace LuaTools.Domain.Downloads;

// ── REL-001: formal state machine for DownloadJob/DownloadItem ───────────────
// Before this, `item.Status = X` was assigned from a dozen places with no notion of which
// transitions were legal — a Completed row could be dragged back to Downloading by a bug and
// nothing would notice. Now every status change goes through TransitionTo, which validates
// against the table below and remembers WHY the last transition happened.

// ── REL-002: what survives a crash ───────────────────────────────────────────
// A DownloadJob holds delegates — it can never be fully serialized, and pretending otherwise
// would resurrect jobs with stale closures. What CAN persist is the item's identity and
// status, enough for the queue to (a) not silently lose that a download existed and (b) mark
// it interrupted on restart instead of pretending it finished.

public sealed record QueueSnapshot(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("items")] List<QueueItemSnapshot> Items)
{
    public const int CurrentVersion = 1;
}
