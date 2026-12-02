using System.Globalization;
using LuaTools.Domain;
using LuaTools.Domain.AppInfo;

namespace LuaTools.Application.Abstractions;

/// <summary>
/// Localized rendering of <see cref="ExternalManifestChange"/>s (LT-ACF-004) through
/// <see cref="IAppStrings"/> — the notification feed shows Steam-side library drift as
/// human sentences; only here do changes meet the string table.
/// </summary>
public static class ManifestChangeText
{
    /// <summary>Change lines shown per notification before the overflow note.</summary>
    public const int MaxLines = 8;

    /// <summary>One change as a localized sentence ("Counter-Strike 2 was updated by Steam").</summary>
    public static string Localize(ExternalManifestChange change, IAppStrings? strings = null)
    {
        var s = strings ?? NullAppStrings.Instance;
        var name = change.Name ?? change.AppId.ToString(CultureInfo.InvariantCulture);
        return change.Kind switch
        {
            ManifestChangeKind.Added => s.Format(StringKey.ManifestWatch_Added, name),
            ManifestChangeKind.Removed => s.Format(StringKey.ManifestWatch_Removed, name),
            ManifestChangeKind.BuildUpdated => s.Format(StringKey.ManifestWatch_BuildUpdated, name),
            ManifestChangeKind.InstallDirMoved => s.Format(StringKey.ManifestWatch_InstallDirMoved, name),
            ManifestChangeKind.DepotsChanged => s.Format(StringKey.ManifestWatch_DepotsChanged, name),
            ManifestChangeKind.StateChanged => s.Format(StringKey.ManifestWatch_StateChanged, name),
            _ => $"{name}: {change.Kind}",
        };
    }

    /// <summary>
    /// Newline-joined batch for a single notification — capped at <see cref="MaxLines"/>
    /// lines plus an overflow note so a mass event (verify-all, library move) stays readable.
    /// </summary>
    public static string Summarize(IReadOnlyList<ExternalManifestChange> changes, IAppStrings? strings = null)
    {
        var s = strings ?? NullAppStrings.Instance;
        var lines = changes.Take(MaxLines).Select(c => Localize(c, s)).ToList();
        if (changes.Count > MaxLines)
            lines.Add(s.Format(StringKey.ManifestWatch_More, changes.Count - MaxLines));
        return string.Join('\n', lines);
    }
}
