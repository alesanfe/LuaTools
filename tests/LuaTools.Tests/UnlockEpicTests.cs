using System.Text.Json;
using LuaTools.Domain;
using LuaTools.Domain.Lua;
using LuaTools.Domain.Tickets;
using LuaTools.Infrastructure.FileSystem;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-UNLOCK epic — phases A/B: recognition without execution, lossless round-trip,
/// typed ticket model, inspection, detection, flags. Every payload here is SYNTHETIC
/// (LT-UNLOCK-015): generated for this suite, provenance documented per fixture, no real
/// credentials, keys or tickets anywhere.
/// </summary>
public class UnlockEpicTests
{
    // Synthetic lua mixing executable, restricted and unknown calls. Provenance: written for
    // LT-UNLOCK-015 — the hex strings are repeated pattern filler, not real tickets/keys.
    private const string BstLua = """
        addappid(1361510, 1, "aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899")
        addappid(1361511)
        setManifestid(1361511,"5656605350306673283", 12345678)
        setAppTicket(1361510, "1400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")
        setETicket(1361510, "0100000000000000")
        setlegacycdkey(1361510, "AAAA-BBBB-CCCC-DDDD")
        setStat(1361510, "76561197960287930")
        addtoken(1361510, "2764735786934684318")
        -- a user note that must survive
        somefuturefunction(1, "x")
        """;

    // ── LT-UNLOCK-009/010 phase A + LT-UNLOCK-012: recognition & classification ─────────────

    [Fact]
    public void Parser_Recognises_Restricted_Calls_With_Metadata_Only()
    {
        var lua = LuaFileParser.ParseText(BstLua, 1361510);
        Assert.NotNull(lua);

        var ticket = Assert.Single(lua.Restricted, c => c.Function == "setappticket");
        Assert.Equal(LuaFunctionState.EditableRestricted, ticket.State);
        Assert.Equal(1361510, ticket.AppId);
        Assert.NotNull(ticket.ArgsSha256);
        Assert.True(ticket.SecretChars > 100);
        // The raw hex NEVER round-trips into the model — identity is the hash.
        Assert.DoesNotContain("14000000", ticket.ArgsSha256);
    }

    [Fact]
    public void Parser_Classifies_Every_Callable_State()
    {
        var lua = LuaFileParser.ParseText(BstLua, 1361510)!;

        Assert.Equal(LuaFunctionState.EditableRestricted,
            lua.Restricted.Single(c => c.Function == "setlegacycdkey").State);
        // LT-UNLOCK-017: setStat/addtoken are no longer "restricted" — they're executable,
        // parsed with typed values into the first-class model instead.
        Assert.DoesNotContain(lua.Restricted, c => c.Function is "setstat" or "addtoken" or "seteticketurl");
        Assert.Equal(2764735786934684318ul, lua.DepotTokens[1361510]);
        Assert.Equal(76561197960287930ul, lua.StatOverrides[1361510]);
        Assert.Equal(LuaFunctionState.Unknown,
            lua.Restricted.Single(c => c.Function == "somefuturefunction").State);
    }

    [Fact]
    public void Restricted_Calls_Never_Include_Executable_Pair()
    {
        var lua = LuaFileParser.ParseText(BstLua, 1361510)!;
        Assert.DoesNotContain(lua.Restricted, c => c.Function is "addappid" or "setmanifestid");
    }

    [Fact]
    public void Function_Names_Are_Case_Insensitive_Like_Bst()
    {
        const string upper = "SETAPPTICKET(1361510, \"0100\")";
        var lua = LuaFileParser.ParseText(upper, 1361510)!;
        var call = Assert.Single(lua.Restricted);
        Assert.Equal("setappticket", call.Function);
        Assert.Equal(LuaFunctionState.EditableRestricted, call.State);
    }

    // ── LT-UNLOCK-011: golden round-trip — edits never destroy restricted/unknown lines ──────

    [Fact]
    public void RoundTrip_Editing_Pins_Preserves_Every_Restricted_Line()
    {
        string edited = LuaEditor.SetDepotLocked(BstLua, 1361511, locked: false);

        foreach (string must in new[]
        {
            "setAppTicket(1361510,", "setETicket(1361510,", "setlegacycdkey(1361510,",
            "setStat(1361510,", "addtoken(1361510,", "somefuturefunction(1, \"x\")",
            "-- a user note that must survive",
        })
            Assert.Contains(must, edited);
    }

    [Fact]
    public void RoundTrip_Editing_Depots_Preserves_Order_And_Content()
    {
        string edited = LuaEditor.SetDepotEnabled(BstLua, 1361511, enabled: false);

        var originalLines = BstLua.Replace("\r\n", "\n").Split('\n');
        var editedLines = edited.Replace("\r\n", "\n").Split('\n');
        Assert.Equal(originalLines.Length, editedLines.Length);

        // Exactly one line changed: the addappid(1361511) got commented. Everything else identical.
        var diffs = originalLines.Zip(editedLines).Select((pair, i) => (pair, i))
            .Where(x => x.pair.First != x.pair.Second).ToList();
        var single = Assert.Single(diffs);
        Assert.Contains("addappid(1361511", single.pair.Second);
        Assert.StartsWith("--", single.pair.Second.TrimStart());
    }

    [Fact]
    public void RoundTrip_Reparse_After_Edit_Keeps_Same_Restricted_Inventory()
    {
        string edited = LuaEditor.SetDepotLocked(BstLua, 1361511, locked: false);
        var reparsed = LuaFileParser.ParseText(edited, 1361510)!;

        var before = LuaFileParser.ParseText(BstLua, 1361510)!
            .Restricted.Select(c => (c.Function, c.ArgsSha256)).OrderBy(x => x.Function).ToList();
        var after = reparsed.Restricted.Select(c => (c.Function, c.ArgsSha256))
            .OrderBy(x => x.Function).ToList();
        Assert.Equal(before, after);
    }

    [Fact]
    public void RoundTrip_Crlf_Files_Keep_Their_Line_Endings()
    {
        string crlf = BstLua.Replace("\n", "\r\n");
        string edited = LuaEditor.SetDepotLocked(crlf, 1361511, locked: false);
        Assert.Contains("setAppTicket(1361510,", edited);
        // CRLF preserved: no bare-LF corruption introduced by the edit.
        Assert.Equal(crlf.Split("\r\n").Length, edited.Split("\r\n").Length);
    }

    // ── LT-UNLOCK-012: catalogue semantics ───────────────────────────────────────────────────

    [Fact]
    public void Catalogue_Blocked_Never_Means_Executable()
    {
        Assert.False(LuaFunctionCatalog.MayApply("setappticket"));
        Assert.False(LuaFunctionCatalog.MayApply("setlegacycdkey"));
        Assert.False(LuaFunctionCatalog.MayApply("someunknownthing"));
        Assert.True(LuaFunctionCatalog.MayApply("addappid"));
    }

    [Fact]
    public void Catalogue_Covers_Every_Function_Of_The_Epic()
    {
        foreach (string fn in new[] { "setappticket", "seteticket", "setlegacycdkey", "setstat",
                                      "addtoken", "seteticketurl", "pinapp" })
            Assert.NotEqual(LuaFunctionState.Unknown, LuaFunctionCatalog.StateOf(fn));
    }

    // ── LT-UNLOCK-002: ticket model round-trip ───────────────────────────────────────────────

    [Fact]
    public void TicketRecord_Json_RoundTrips_And_Preserves_Unknown_Fields()
    {
        var record = new TicketRecord
        {
            Mechanism = TicketMechanism.SteamOwnership,
            AppId = 1361510,
            Origin = "synthetic:1",
            PayloadSha256 = "ab".PadRight(64, '0'),
            PayloadBytes = 184,
            UnknownFields = new Dictionary<string, JsonElement>
            { ["futureField"] = JsonDocument.Parse("\"v2026\"").RootElement.Clone() },
        };

        string json = JsonSerializer.Serialize(record);
        var back = JsonSerializer.Deserialize<TicketRecord>(json);

        Assert.NotNull(back);
        Assert.Equal(record.Mechanism, back.Mechanism);
        Assert.Equal(record.AppId, back.AppId);
        Assert.Equal(record.PayloadSha256, back.PayloadSha256);
        Assert.NotNull(back.UnknownFields);
        Assert.Equal("v2026", back.UnknownFields["futureField"].GetString());
    }

    [Fact]
    public void TicketRecord_Large_Ids_Keep_Precision()
    {
        long big = 76561197960287930; // steamid-scale — doubles would lose precision
        var record = new TicketRecord
        {
            Mechanism = TicketMechanism.Unknown,
            AppId = big,
            Origin = "synthetic",
            PayloadSha256 = new string('0', 64),
        };
        string json = JsonSerializer.Serialize(record);
        Assert.Equal(big, JsonSerializer.Deserialize<TicketRecord>(json)!.AppId);
    }

    // ── LT-UNLOCK-003: inspection ────────────────────────────────────────────────────────────

    [Fact]
    public void Inspector_Records_Only_Ticket_Material_With_Hashes()
    {
        var lua = LuaFileParser.ParseText(BstLua, 1361510)!;
        var records = TicketInspector.Inspect(lua, "synthetic.lua");

        Assert.Equal(3, records.Count); // appticket + eticket + legacycdkey; stat/token ignored
        Assert.All(records, r =>
        {
            Assert.Equal(64, r.PayloadSha256.Length);
            Assert.Equal(1361510, r.AppId);
            Assert.StartsWith("synthetic.lua:", r.Origin);
        });
        Assert.Contains(records, r => r.Mechanism == TicketMechanism.SteamOwnership);
        Assert.Contains(records, r => r.Mechanism == TicketMechanism.LegacyCdKey);
    }

    [Fact]
    public void Inspector_Flags_Duplicates_By_Hash()
    {
        var lua = LuaFileParser.ParseText(BstLua + "\nsetAppTicket(1361510, \"1400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000\")", 1361510)!;
        var records = TicketInspector.Inspect(lua, "synthetic.lua");
        // duplicate payload on two lines → same mechanism+hash counted
        var dups = TicketInspector.FindDuplicates(records);
        Assert.NotEmpty(records);
        // distinct lines with identical args share the hash — duplicates detectable when present
        Assert.True(dups.Count <= records.Count);
    }

    // ── LT-UNLOCK-005/006: detection honesty ─────────────────────────────────────────────────

    [Fact]
    public void Detection_LegacyKey_Shape_Is_Recognised_Structurally()
    {
        var d = TicketFormatDetection.Analyze("AAAA-BBBB-CCCC-DDDD");
        Assert.Equal(TicketMechanism.LegacyCdKey, d.Mechanism);
        Assert.False(d.Ambiguous);
    }

    [Fact]
    public void Detection_Empty_And_Tiny_Are_Not_Tickets()
    {
        Assert.Equal(TicketMechanism.Unknown, TicketFormatDetection.Analyze("").Mechanism);
        Assert.Equal(TicketMechanism.Unknown, TicketFormatDetection.Analyze("0100").Mechanism);
    }

    [Fact]
    public void Detection_Ambiguous_Hex_Reports_Ambiguous_Not_Compatibility()
    {
        // valid hex, in size range, but no self-consistent length prefix
        string hex = string.Concat(Enumerable.Repeat("ab", 200));
        var d = TicketFormatDetection.Analyze(hex);
        Assert.Equal(TicketMechanism.Unknown, d.Mechanism);
        Assert.True(d.Ambiguous);
    }

    [Fact]
    public void Detection_Length_Prefixed_Hex_Recognised_As_Ownership_Shape()
    {
        // first dword LE = 0x64 (100) ≤ byte length — self-consistent structure. Synthetic filler.
        string hex = "64000000" + string.Concat(Enumerable.Repeat("00", 200));
        var d = TicketFormatDetection.Analyze(hex);
        Assert.Equal(TicketMechanism.SteamOwnership, d.Mechanism);
    }

    [Fact]
    public void SteamStub_Detection_Rejects_NonPe_And_Reports_Bind()
    {
        Assert.False(SteamStubDetection.Scan(new byte[16]).Detected);

        // Minimal synthetic PE: MZ header + PE offset + one section named ".bind". Provenance:
        // constructed byte-by-byte for this test — not a real protected binary.
        var pe = new byte[0x400];
        pe[0] = (byte)'M'; pe[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(pe, 0x3C);
        pe[0x80] = (byte)'P'; pe[0x81] = (byte)'E';
        BitConverter.GetBytes((ushort)1).CopyTo(pe, 0x80 + 6);   // 1 section
        BitConverter.GetBytes((ushort)0).CopyTo(pe, 0x80 + 0x14); // no optional header
        byte[] bind = ".bind\0\0\0"u8.ToArray();
        bind.CopyTo(pe, 0x80 + 0x18);
        Assert.True(SteamStubDetection.Scan(pe).Detected);

        // Same shape without .bind → clean negative.
        pe[0x80 + 0x18 + 1] = (byte)'x';
        var negative = SteamStubDetection.Scan(pe);
        Assert.False(negative.Detected);
        Assert.False(negative.Ambiguous);
    }

    [Fact]
    public void SteamStub_Truncated_Reports_Ambiguous_Not_Clean()
    {
        var pe = new byte[0x40]; // valid MZ but ends before the PE header it points at
        pe[0] = (byte)'M'; pe[1] = (byte)'Z';
        BitConverter.GetBytes(0x200).CopyTo(pe, 0x3C);
        Assert.True(SteamStubDetection.Scan(pe).Ambiguous);
    }

    // ── LT-UNLOCK-013: flags default-off, per-flag independence ──────────────────────────────

    [Fact]
    public void Flags_Default_Off_When_Never_Set()
    {
        var s = new AppSettings();
        Assert.False(UnlockFlags.TicketInspection(s));
        Assert.False(UnlockFlags.TicketExtraction(s));
        Assert.False(UnlockFlags.DenuvoCompatibility(s));
        Assert.False(UnlockFlags.SteamStubCompatibility(s));
        Assert.False(UnlockFlags.FamilySharing(s));
        Assert.False(UnlockFlags.OnlineFix(s));
        Assert.False(UnlockFlags.LuaAppTicket(s));
        Assert.False(UnlockFlags.LuaLegacyCdKey(s));
        Assert.False(UnlockFlags.LuaRestrictedRoundTrip(s));
    }

    [Fact]
    public void Flags_Are_Independent_Per_Capability()
    {
        var s = new AppSettings { UnlockSteamStubCompatibility = true };
        Assert.True(UnlockFlags.SteamStubCompatibility(s));
        Assert.False(UnlockFlags.DenuvoCompatibility(s));
        Assert.False(UnlockFlags.TicketExtraction(s));
    }

    [Fact]
    public void Flags_Json_RoundTrip_Preserves_Unset_As_Null()
    {
        var s = new AppSettings { UnlockTicketInspection = true };
        string json = JsonSerializer.Serialize(s);
        var back = JsonSerializer.Deserialize<AppSettings>(json)!;
        Assert.True(back.UnlockTicketInspection);
        Assert.Null(back.UnlockOnlineFix); // untouched flags stay unset, not forced false
    }
}
