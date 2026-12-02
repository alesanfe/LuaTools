namespace LuaTools.Domain.AppInfo;

/// <summary>
/// LT-ACF-004: one observed difference between the last manifest scan and this one —
/// Steam writes appmanifests itself, so drift means "Steam did something while we weren't
/// writing" (update finished, app added/removed, files moved). Old/New carry the human-readable
/// before/after (buildid, installdir, flag set, depot summary); null where a side doesn't apply.
/// </summary>
public sealed record ExternalManifestChange(
    ManifestChangeKind Kind,
    long AppId,
    string? Name,
    string? Old,
    string? New);
