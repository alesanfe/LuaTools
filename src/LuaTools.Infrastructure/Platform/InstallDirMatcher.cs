using System.IO;
using System.Text.RegularExpressions;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Picks the folder a game is really installed in when nothing in Steam points at it.
/// Matching is deliberately conservative: exact/normalized name equality plus the app's own
/// launch executable. A wrong adoption is much more expensive than no adoption.
/// </summary>
public static partial class InstallDirMatcher
{
    /// <summary>
    /// Best candidate folder under <paramref name="candidates"/> for <paramref name="installDir"/>,
    /// or null. <paramref name="launchExe"/> is the appinfo launch executable relative to the
    /// install root; when null, any top-level executable is accepted.
    /// </summary>
    public static string? Match(
        string? installDir, string? launchExe, IEnumerable<string>? candidates, IFileSystem fs)
    {
        ArgumentNullException.ThrowIfNull(fs);
        if (candidates is null || string.IsNullOrWhiteSpace(installDir)) return null;

        string wanted = Normalize(installDir);
        if (wanted.Length == 0) return null;

        string? best = null;
        int bestScore = 0;
        foreach (string candidate in candidates)
        {
            string name = Path.GetFileName(candidate.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (name.Length == 0) continue;

            int score = 0;
            if (string.Equals(name, installDir.Trim(), StringComparison.OrdinalIgnoreCase)) score = 2;
            else if (string.Equals(Normalize(name), wanted, StringComparison.Ordinal)) score = 1;
            if (score == 0 || score < bestScore) continue;
            if (!HasLaunchExe(candidate, launchExe, fs)) continue;

            // Equal score keeps the first candidate so enumeration order cannot make the result
            // flap between two plausible folders.
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>
    /// Lowercase, single-spaced, minus copy decoration: version tails, copy/backup suffixes and
    /// one trailing plural-like "s". Applied to both sides of the comparison.
    /// </summary>
    internal static string Normalize(string value)
    {
        string s = value.Trim().ToLowerInvariant();
        s = string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        while (true)
        {
            int space = s.LastIndexOf(' ');
            if (space <= 0) break;

            string tail = s[(space + 1)..];
            bool drop = tail is "copy" or "kopie" or "copia" or "backup" || VersionTailRegex().IsMatch(tail);
            if (!drop) break;
            s = s[..space].TrimEnd();
        }

        s = s.TrimEnd(' ', '.', '-', '_', '(', ')', '[', ']', ',');
        if (s.Length > 4 && s.EndsWith('s')) s = s[..^1];
        return s;
    }

    /// <summary>"v1.2.3", "(1.0)", "1.0.0.1" — folder-name version suffix shapes.</summary>
    [GeneratedRegex(@"^\(?v?[0-9]+(?:\.[0-9]+)+\)?$", RegexOptions.IgnoreCase, 500)]
    private static partial Regex VersionTailRegex();

    private static bool HasLaunchExe(string dir, string? launchExe, IFileSystem fs)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(launchExe))
            {
                string relative = launchExe
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);
                string full = Path.GetFullPath(Path.Combine(dir, relative));
                return IsInside(dir, full) && fs.FileExists(full);
            }

            return fs.EnumerateFiles(dir, "*.exe").Any();
        }
        catch
        {
            // An unreadable candidate is not adoptable.
            return false;
        }
    }

    private static bool IsInside(string dir, string full)
    {
        string root = Path.GetFullPath(dir).TrimEnd(
            Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}
