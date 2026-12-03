using LuaTools.Domain;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Validation and planning for reversible game fixes. Pure logic — every filesystem fact arrives
/// through delegates — so the paranoid matrix (traversal, journal substitution, swapped backups,
/// user-modified files) is fully testable. Ported from nicetrykiddo/LuaToolsLinux (MIT)
/// GameFixInstaller's Revert, ADR-0018 slice 4.
/// </summary>
public static class FixJournalValidator
{
    /// <summary>True when <paramref name="relative"/> is a safe game-relative path: no rootedness,
    /// no traversal segments, no empty parts. The reference implementation normalizes separators
    /// before checking — a mixed-separator "..\\x/.." must not sneak through on either OS.</summary>
    public static bool IsSafeRelativePath(string relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return false;
        if (relative.Length > 512) return false;
        string normalized = relative.Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':')) return false; // rooted / drive
        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..") return false;
        }
        return true;
    }

    /// <summary>Journal ownership check: the record must belong to exactly this game and fix —
    /// a journal dropped in from another game must never drive deletions here.</summary>
    public static string? ValidateOwnership(FixJournal journal, long appId, string fixId)
    {
        if (journal.AppId != appId || !string.Equals(journal.FixId, fixId, StringComparison.Ordinal))
            return "Fix journal belongs to another game or fix.";
        if (journal.Files.Count == 0) return "Fix journal lists no files.";
        if (journal.Files.Count > 4096) return "Fix journal exceeds the entry cap.";
        return null;
    }

    /// <summary>
    /// Computes the validated revert plan, or returns a user-facing error. Every check of the
    /// reference implementation is preserved: duplicate targets, backup-path shape and confinement,
    /// backup hash integrity, and — critically — the user-data guard: a file whose current hash is
    /// neither the pre-fix nor the post-fix hash was modified outside the fix, and reverting it
    /// would destroy user data, so the whole revert refuses.
    /// </summary>
    /// <param name="fileExists">Target-exists probe for a game-relative path.</param>
    /// <param name="hashOfFile">SHA-256 hex of a game-relative target, or null when absent.</param>
    /// <param name="hashOfBackup">SHA-256 hex of a backup by its journal-relative path, or null when absent.</param>
    public static (IReadOnlyList<FixRevertOperation>? Plan, string? Error) PlanRevert(
        FixJournal journal,
        Func<string, bool> fileExists,
        Func<string, string?> hashOfFile,
        Func<string, string?> hashOfBackup)
    {
        var operations = new List<FixRevertOperation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in journal.Files)
        {
            if (!IsSafeRelativePath(entry.RelativePath))
                return (null, "Unsafe path in fix journal: " + entry.RelativePath);
            if (!seen.Add(entry.RelativePath))
                return (null, "Duplicate path in fix journal.");

            if (entry.Action.Equals("modified", StringComparison.Ordinal))
            {
                // backup reference must be well-formed and confined to the fix's own backup dir
                if (string.IsNullOrEmpty(entry.BackupPath))
                    return (null, "Invalid backup path in fix journal.");
                string backupRel = entry.BackupPath.Replace('\\', '/');
                if (!IsSafeRelativePath(backupRel) || backupRel.StartsWith("..", StringComparison.Ordinal))
                    return (null, "Invalid backup path in fix journal.");

                string? backupHash = hashOfBackup(backupRel);
                if (backupHash is null)
                    return (null, "A backup is missing or unsafe: " + backupRel);
                if (entry.HashBefore is not null
                    && !string.Equals(backupHash, entry.HashBefore, StringComparison.OrdinalIgnoreCase))
                    return (null, "A fix backup failed its hash check.");

                // user-data guard: refuse when the target is neither pre- nor post-fix content
                string? current = hashOfFile(entry.RelativePath);
                if (current is null)
                    return (null, "Game file changed since applying the fix: " + entry.RelativePath);
                if (entry.HashBefore is not null && entry.HashAfter is not null
                    && !string.Equals(current, entry.HashBefore, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(current, entry.HashAfter, StringComparison.OrdinalIgnoreCase))
                    return (null, "Game file changed since applying the fix: " + entry.RelativePath);

                operations.Add(new(entry.RelativePath, RestoreBackup: true, backupRel));
            }
            else if (entry.Action.Equals("added", StringComparison.Ordinal))
            {
                // same guard for additions: the user may have edited the added file
                if (fileExists(entry.RelativePath)
                    && (entry.HashAfter is null
                        || !string.Equals(hashOfFile(entry.RelativePath), entry.HashAfter, StringComparison.OrdinalIgnoreCase)))
                    return (null, "Added file changed since applying the fix: " + entry.RelativePath);
                operations.Add(new(entry.RelativePath, RestoreBackup: false, null));
            }
            else
            {
                return (null, "Unknown fix action in journal.");
            }
        }

        return (operations, null);
    }
}
