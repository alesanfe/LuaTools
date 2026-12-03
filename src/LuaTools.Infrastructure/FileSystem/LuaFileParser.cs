using System.IO;
using System.Text.RegularExpressions;

using System.Globalization;
using LuaTools.Domain.Lua;
namespace LuaTools.Infrastructure.FileSystem;

/// <summary>
/// Reads the addappid()/setManifestid() lines from a stplug-in lua file so the detail view can
/// show what a game actually unlocks (base app, DLC ids, depot ids + whether a key is present).
/// </summary>
public static partial class LuaFileParser
{
    // Matched against ONE line at a time (see Parse), so \s can't cross newlines and collapse
    // multiple addappid lines into a single match.
    // addappid(123)                    -> id only
    // addappid(123, 1, "key")  -- Name -> id + key + optional trailing comment
    [GeneratedRegex(@"addappid\s*\(\s*(?<id>\d+)\s*(?:,\s*\d+\s*(?:,\s*""(?<key>[^""]*)"")?)?\s*\)[ \t]*(?:--[ \t]*(?<comment>.*?)[ \t]*)?$",
        RegexOptions.IgnoreCase, 500)]
    private static partial Regex AddAppIdRegex();

    // setManifestid(depotid, "manifestid", size) — the third argument is optional and is the depot's
    // size on disk, which is the only size available for a depot Steam's app info never mentions.
    [GeneratedRegex(@"setManifestid\s*\(\s*(?<depot>\d+)\s*,\s*""(?<manifest>\d+)""\s*(?:,\s*(?<size>\d+))?",
        RegexOptions.IgnoreCase, 500)]
    private static partial Regex SetManifestRegex();

    // Strips a trailing "(123456) ..." / "デポ" tail that Hubcap appends to depot comments.
    [GeneratedRegex(@"\s*\(\d+\)\s*\S*\s*$", RegexOptions.None, 500)]
    private static partial Regex CommentTailRegex();

    /// <summary>Tidy a raw lua trailing comment into a display name (drops Hubcap's "(id) デポ" tail).</summary>
    private static string? CleanComment(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        // Reject commented-out code (e.g. "setManifestid(...)", "addappid(...)"), not a human name.
        if (s.Contains("setManifestid", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("addappid", StringComparison.OrdinalIgnoreCase) ||
            s.Contains("addtoken", StringComparison.OrdinalIgnoreCase))
            return null;
        s = CommentTailRegex().Replace(s, "").Trim();
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    public static LuaContents? Parse(string filePath, long appIdFromName, IFileSystem? fs = null)
    {
        try { return ParseText((fs ?? PhysicalFileSystem.Instance).ReadAllText(filePath), appIdFromName); }
        catch { return null; } // unreadable. Caller shows "couldn't read"
    }

    /// <summary>The mutable collections a single pass over the lua's lines fills in.</summary>
    private sealed class ScanResult
    {
        public List<long> Order { get; } = [];
        public Dictionary<long, string?> KeyById { get; } = new();
        public Dictionary<long, string> CommentById { get; } = new();
        public Dictionary<long, string> Manifests { get; } = new();          // active pins
        public Dictionary<long, long> Sizes { get; } = new();                // setManifestid's 3rd arg
        public Dictionary<long, string> CommentedManifests { get; } = new(); // pins disabled by Auto Update
        public List<long> DisabledOrder { get; } = new();                    // addappid lines commented out
        public Dictionary<long, string?> DisabledKeyById { get; } = new();
    }

    /// <summary>DEP-003: same parse as <see cref="Parse"/> but over in-memory text, so a stored
    /// variant can be validated without touching disk.</summary>
    public static LuaContents? ParseText(string text, long appIdFromName)
    {
        try
        {
            var scan = ScanLines(text);
            var entries = BuildEntries(scan);
            var disabled = BuildDisabledEntries(scan);

            // The base app is the first addappid id (matches how the files are generated).
            long baseId = entries.Count > 0 ? entries[0].Id : appIdFromName;
            var appliable = LuaAppliableParser.Extract(text);
            return new LuaContents(baseId, entries, scan.Manifests, scan.CommentedManifests, disabled,
                LuaCallScanner.Scan(text), appliable.DepotTokens, appliable.StatOverrides, appliable.ETicketEndpoints,
                LuaKernelValidator.Validate(text));
        }
        catch
        {
            return null; // unreadable / malformed. Caller shows "couldn't read"
        }
    }

    /// <summary>Single pass over the lua's lines, filling every scan bucket.</summary>
    private static ScanResult ScanLines(string text)
    {
        // An id can appear twice: addappid(id) then addappid(id, 1, "key"). Merge so a key from
        // ANY occurrence counts (keeping first-seen order), otherwise the keyless line wins and
        // we'd wrongly report the depot/DLC as "not in lua".
        var scan = new ScanResult();

        // Match one line at a time: a single-line regex can't span lines, so each addappid stays
        // distinct (a multiline regex with \s* was collapsing the whole file into one match).
        foreach (string rawLine in text.Split('\n'))
            ScanLine(scan, rawLine);

        return scan;
    }

    /// <summary>Fold one raw lua line into the scan buckets.</summary>
    private static void ScanLine(ScanResult scan, string rawLine)
    {
        var order = scan.Order;
        var keyById = scan.KeyById;
        var commentById = scan.CommentById;
        var manifests = scan.Manifests;
        var sizes = scan.Sizes;
        var commentedManifests = scan.CommentedManifests;
        var disabledOrder = scan.DisabledOrder;
        var disabledKeyById = scan.DisabledKeyById;

        // Trim both ends: a trailing '\r' (from CRLF files) would break the $-anchored regex.
        string line = rawLine.Trim();
        bool commented = line.StartsWith("--", StringComparison.Ordinal);

        // Manifest pins are collected from BOTH commented and uncommented lines, into separate
        // buckets. Scanning the whole file text at once (as this used to) can't tell them apart,
        // so a lua whose pins were commented out by "Auto Update Apps" still looked pinned.
        var pin = SetManifestRegex().Match(line);
        if (pin.Success && long.TryParse(pin.Groups["depot"].Value, CultureInfo.InvariantCulture, out long depot))
        {
            (commented ? commentedManifests : manifests)[depot] = pin.Groups["manifest"].Value;

            // Taken from a commented pin too: the line is disabled as a version LOCK, but the
            // size it records is still this depot's size and is otherwise unobtainable offline.
            if (pin.Groups["size"].Success && long.TryParse(pin.Groups["size"].Value, CultureInfo.InvariantCulture, out long sz) && sz > 0)
                sizes.TryAdd(depot, sz);
        }

        // A commented-out addappid is a DISABLED declaration, not an active one. Matched against
        // the line with its "--" stripped so it can still be recognised and reported separately.
        var m = AddAppIdRegex().Match(commented ? line.TrimStart('-', ' ') : line);
        if (!m.Success || !long.TryParse(m.Groups["id"].Value, CultureInfo.InvariantCulture, out long id)) return;

        string? key = m.Groups["key"].Success && !string.IsNullOrEmpty(m.Groups["key"].Value)
            ? m.Groups["key"].Value
            : null;

        // Keep the best (longest) trailing comment seen for this id. It's the human name
        // ('addappid(2784471, …) -- Depot 2784471'). Captured for commented-out lines too, and
        // BEFORE the disabled branch below returns: switching a depot off must not also strip its
        // name off the row, leaving a bare "Depot".
        string? comment = CleanComment(m.Groups["comment"].Success ? m.Groups["comment"].Value : null);
        if (comment is not null &&
            (!commentById.TryGetValue(id, out var prev) || comment.Length > prev.Length))
            commentById[id] = comment;

        // Merge keeps the first key seen for an id: a keyed line must never be overwritten by a
        // later bare addappid(id) for the same depot (same reasoning as the old bool OR-merge).
        if (commented)
        {
            if (disabledKeyById.TryGetValue(id, out var hadKey)) disabledKeyById[id] = hadKey ?? key;
            else { disabledKeyById[id] = key; disabledOrder.Add(id); }
            return;
        }
        if (keyById.TryGetValue(id, out var existing))
            keyById[id] = existing ?? key;
        else { keyById[id] = key; order.Add(id); }
    }

    /// <summary>Project the scanned ids into entries, keeping first-seen order.</summary>
    private static List<LuaEntry> BuildEntries(ScanResult scan) =>
        scan.Order
            .Select(id => new LuaEntry(id, scan.KeyById[id],
                scan.Manifests.TryGetValue(id, out var mid) ? mid : null,
                scan.CommentedManifests.TryGetValue(id, out var cmid) ? cmid : null,
                scan.CommentById.TryGetValue(id, out var c) ? c : null)
            { SizeOnDisk = scan.Sizes.TryGetValue(id, out long sz) ? sz : null })
            .ToList();

    /// <summary>Project ids whose addappid lines are ALL commented out into disabled entries.</summary>
    private static List<LuaEntry> BuildDisabledEntries(ScanResult scan) =>
        // Ids that are ONLY commented out. An id with both an active and a commented line is active
        // (the merge above already counted it), so it must not also be reported as disabled.
        scan.DisabledOrder
            .Where(id => !scan.KeyById.ContainsKey(id))
            .Select(id => new LuaEntry(id, scan.DisabledKeyById[id],
                scan.Manifests.TryGetValue(id, out var dmid) ? dmid : null,
                scan.CommentedManifests.TryGetValue(id, out var dcmid) ? dcmid : null,
                scan.CommentById.TryGetValue(id, out var dc) ? dc : null)
            { SizeOnDisk = scan.Sizes.TryGetValue(id, out long dsz) ? dsz : null })
            .ToList();

    /// <summary>Diff old vs new lua by entry id: what the new lua adds and what it removes.</summary>
    public static LuaDiff Diff(LuaContents? oldLua, LuaContents newLua)
    {
        var oldIds = oldLua?.Entries.Select(e => e.Id).ToHashSet() ?? [];
        var newIds = newLua.Entries.Select(e => e.Id).ToHashSet();

        var added = newLua.Entries.Where(e => !oldIds.Contains(e.Id)).ToList();
        var removed = oldLua?.Entries.Where(e => !newIds.Contains(e.Id)).ToList() ?? [];
        return new LuaDiff(added, removed);
    }
}
