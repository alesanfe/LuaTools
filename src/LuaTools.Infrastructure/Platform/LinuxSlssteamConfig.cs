using System.Globalization;
using System.Text;

namespace LuaTools.Infrastructure.Platform;

/// <summary>
/// Pure text surgery on SLSsteam's <c>config.yaml</c> <c>AdditionalApps</c> list — the entries
/// SLSsteam actually INJECTS licenses for. No IO: the caller owns reads, backup-once, and writes,
/// so the full matrix runs on any OS inside the platform-neutral target.
/// </summary>
/// <remarks>
/// Semantics ported from Kanax01/LuaTools-Linux (MIT) SlsSteamService — see
/// adr/ADR-0018-incorporacion-ports-linux.md — with one deliberate hardening: removals are scoped
/// to the AdditionalApps BLOCK instead of the whole file. The reference implementation deletes any
/// matching "- id" line anywhere, which would eat entries a user placed under a different key;
/// here a line only counts inside the block that starts at the column-0 key and ends at the next
/// column-0 key. Two measured truths from the reference that must not regress: (1) it is
/// AdditionalApps, not AppIds — AppIds only filters existing account licenses, AdditionalApps is
/// the injection list (measured live against app 70); (2) the key must anchor at column 0 because
/// stock templates carry commented decoys ("#AdditionalApps:") an unanchored match hits first.
/// </remarks>
public static class LinuxSlssteamConfig
{
    /// <summary>True when <paramref name="appId"/> already appears as an entry inside the
    /// AdditionalApps block.</summary>
    public static bool HasApp(string configText, long appId) =>
        Entries(configText).Contains(appId);

    /// <summary>All numeric entries inside the AdditionalApps block, in file order.</summary>
    public static IReadOnlyList<long> Entries(string configText)
    {
        var result = new List<long>();
        foreach (var line in BlockLines(configText))
        {
            var trimmed = line.AsSpan().Trim();
            if (trimmed.StartsWith("-") && long.TryParse(trimmed[1..].Trim(), CultureInfo.InvariantCulture, out long id))
                result.Add(id);
        }
        return result;
    }

    /// <summary>Returns the text with <paramref name="appId"/> appended to AdditionalApps, or null
    /// when no change is needed (already present) / impossible (key missing). The insertion rides
    /// on the key line itself, so entries land even when the block is empty.</summary>
    public static string? AddEntry(string configText, long appId)
    {
        if (HasApp(configText, appId)) return null;
        int keyEnd = FindKeyLineEnd(configText);
        if (keyEnd < 0) return null;
        string newline = configText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return configText.Insert(keyEnd, $"{newline}  - {appId}");
    }

    /// <summary>Returns the text with every entry for <paramref name="appId"/> removed from inside
    /// the AdditionalApps block only, or null when nothing matched. Entries under other keys are
    /// untouched (the hardening documented above).</summary>
    public static string? RemoveEntry(string configText, long appId)
    {
        var (blockStart, blockEnd) = FindBlockSpan(configText);
        if (blockStart < 0) return null;

        var sb = new StringBuilder(configText.Length);
        sb.Append(configText, 0, blockStart);

        bool removed = false;
        string block = configText[blockStart..blockEnd];
        int pos = 0;
        foreach (var line in block.Split('\n'))
        {
            var trimmed = line.AsSpan().Trim();
            bool isTarget = trimmed.StartsWith("-")
                && long.TryParse(trimmed[1..].Trim().TrimEnd('\r'), CultureInfo.InvariantCulture, out long id)
                && id == appId;
            if (isTarget) { removed = true; continue; }
            if (pos > 0) sb.Append('\n');
            sb.Append(line);
            pos++;
        }
        if (!removed) return null;

        sb.Append(configText, blockEnd, configText.Length - blockEnd);
        return sb.ToString();
    }

    /// <summary>The full AceSLS stock template with any pre-existing AdditionalApps preserved.
    /// Ported verbatim-structure from the reference implementation: NotifyInit off so Steam start
    /// stays silent, DisableCloud/DisableUpdates on so the shim doesn't fight the client.</summary>
    public static string BuildTemplate(IEnumerable<long> preservedApps)
    {
        var apps = preservedApps.Distinct().ToList();
        string appsBlock = apps.Count == 0
            ? ""
            : string.Concat(apps.Select(id => $"\n  - {id}"));
        return "# AceSLS/SLSsteam config (managed by LuaTools). AdditionalApps is what gets licensed.\n"
            + "\n"
            + "DisableFamilyShareLock: no\n"
            + "UseWhitelist: no\n"
            + "AppIds:\n"
            + "AdditionalApps:" + appsBlock + "\n"
            + "DlcData:\n"
            + "AppTokens:\n"
            + "CDKeys:\n"
            + "FakeOffline:\n"
            + "FakeAppIds:\n"
            + "ManifestIds:\n"
            + "DepotBlacklist:\n"
            + "IdleStatus:\n"
            + "  AppId: 0\n"
            + "  Title: \"\"\n"
            + "GameTitles:\n"
            + "SubscriptionTimestamps:\n"
            + "DenuvoGames:\n"
            + "SteamIdOverride:\n"
            + "MaxSchemaTries: 10\n"
            + "LaunchOptions:\n"
            + "SafeMode: no\n"
            + "WarnHashMissmatch: no\n"
            + "NotifyInit: no\n"
            + "API: no\n"
            + "Plugins: no\n"
            + "DisableCloud: yes\n"
            + "DisableUpdates: yes\n"
            + "FakeName: \"\"\n"
            + "FakeEmail: \"\"\n"
            + "FakeWalletBalance: 0\n"
            + "LogLevels: 0xff\n"
            + "DumpClientInterfaces: no\n"
            + "ExtendedLogging: no\n";
    }

    /// <summary>Whether <paramref name="existing"/> is missing or is one of our/older stub configs
    /// that should be replaced with the full template (preserving entries, caller's job).</summary>
    public static bool NeedsFullTemplate(string? existing) =>
        existing is null
        || existing.Contains("Written by LuaTools", StringComparison.Ordinal)
        || !existing.Contains("DisableFamilyShareLock:", StringComparison.Ordinal)
        || !existing.Contains("MaxSchemaTries:", StringComparison.Ordinal);

    /// <summary>End index (exclusive) of the column-0 <c>AdditionalApps:</c> key line's content,
    /// i.e. the insertion point for a first entry. -1 when the key is absent or only present
    /// commented. The line terminator itself is not included.</summary>
    private static int FindKeyLineEnd(string text)
    {
        int pos = 0;
        while (pos < text.Length)
        {
            int lineEnd = text.IndexOf('\n', pos);
            if (lineEnd < 0) lineEnd = text.Length;
            var line = text.AsSpan(pos, lineEnd - pos).TrimEnd('\r');
            if (line.StartsWith("AdditionalApps:") && line.TrimEnd().Length == "AdditionalApps:".Length)
                return pos + line.Length;
            pos = lineEnd + 1;
        }
        return -1;
    }

    /// <summary>Span of the AdditionalApps block content: from just after the key line through the
    /// last line before the next column-0 key (or EOF). (-1, -1) when the key is absent.</summary>
    private static (int Start, int End) FindBlockSpan(string text)
    {
        int keyEnd = FindKeyLineEnd(text);
        if (keyEnd < 0) return (-1, -1);

        // skip the key line's own terminator
        int pos = keyEnd;
        if (pos < text.Length && text[pos] == '\r') pos++;
        if (pos < text.Length && text[pos] == '\n') pos++;
        int start = pos;

        while (pos < text.Length)
        {
            int lineEnd = text.IndexOf('\n', pos);
            if (lineEnd < 0) lineEnd = text.Length;
            // a column-0 non-empty line that isn't whitespace starts the next key — block ends here
            if (lineEnd > pos && text[pos] != ' ' && text[pos] != '\t' && text[pos] != '\r')
                return (start, pos > start ? pos - 1 : pos); // exclude preceding newline
            pos = lineEnd + 1;
        }
        return (start, text.Length);
    }

    /// <summary>Lines of the AdditionalApps block content.</summary>
    private static IEnumerable<string> BlockLines(string text)
    {
        var (start, end) = FindBlockSpan(text);
        if (start < 0 || end <= start) yield break;
        foreach (var line in text[start..end].Split('\n'))
            yield return line;
    }
}
