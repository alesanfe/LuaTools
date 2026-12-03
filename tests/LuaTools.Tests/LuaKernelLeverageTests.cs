using LuaTools.Domain.Lua;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-UNLOCK-017: leverage of the non-blocked kernel functions — typed extraction, kernel-exact
/// validation, truthful catalog. Edge cases mirror LuaConfig.cpp + OSTPlatform::Numbers exactly.
/// </summary>
public class LuaKernelLeverageTests
{
    // ── Typed extraction — what the kernel WILL apply ──

    [Fact]
    public void Extract_Tokens_And_Stats_Typed_With_Values()
    {
        var data = LuaAppliableParser.Extract(
            "addtoken(1234, \"12345678901234567890\")\n" +
            "setStat(1234, \"76561198000000000\")\n" +
            "seteticketurl(\"https://backend.example/eticket\")\n");

        Assert.Equal(12345678901234567890ul, data.DepotTokens[1234]);
        Assert.Equal(76561198000000000ul, data.StatOverrides[1234]);
        Assert.Equal("https://backend.example/eticket", Assert.Single(data.ETicketEndpoints));
    }

    [Fact]
    public void Extract_Rejects_Kernel_Invalid_Lines_So_Model_Matches_Kernel_Reality()
    {
        var data = LuaAppliableParser.Extract(
            "addtoken(1234, \"notdigits\")\n" +       // kernel: luaL_error no-op
            "addtoken(99999999999, \"42\")\n" +        // appid > uint32: no-op
            "setStat(1234, \"abc\")\n");               // non-digit steamid: no-op

        Assert.Empty(data.DepotTokens);
        Assert.Empty(data.StatOverrides);
    }

    [Fact]
    public void Extract_Last_Wins_On_Repeated_Entries_Like_Kernel_Unordered_Map()
    {
        var data = LuaAppliableParser.Extract(
            "addtoken(100, \"1\")\naddtoken(100, \"2\")\n");
        Assert.Equal(2ul, data.DepotTokens[100]);
    }

    [Fact]
    public void Extract_Commented_Lines_Are_Not_Applied()
    {
        var data = LuaAppliableParser.Extract("-- addtoken(100, \"5\")\n");
        Assert.Empty(data.DepotTokens);
    }

    [Fact]
    public void Extract_Empty_Url_Disables_And_Is_Not_Listed()
    {
        // Kernel contract: seteticketurl("") or omitting the call disables the endpoint.
        var data = LuaAppliableParser.Extract("seteticketurl(\"\")\n");
        Assert.Empty(data.ETicketEndpoints);
    }

    // ── Kernel-exact validation — dead lines become visible ──

    [Fact]
    public void Validate_Clean_File_Has_No_Issues()
    {
        var issues = LuaKernelValidator.Validate(
            "addtoken(1234, \"12345678901234567890\")\nsetStat(1234, \"76561198000000000\")\n");
        Assert.Empty(issues);
    }

    [Fact]
    public void Validate_Non_Numeric_Token_Is_NoOp()
    {
        var issue = Assert.Single(LuaKernelValidator.Validate("addtoken(1234, \"abc\")\n"));
        Assert.Equal(LuaKernelIssueKind.TokenNotNumeric, issue.Kind);
        Assert.Equal(1234, issue.AppId);
    }

    [Fact]
    public void Validate_Missing_Token_Is_NoOp_Even_Though_Kernel_Logs_Nothing()
    {
        // addtoken(1234) with no second arg: kernel runs it WITHOUT error and WITHOUT effect —
        // the most silent failure of all.
        var issue = Assert.Single(LuaKernelValidator.Validate("addtoken(1234)\n"));
        Assert.Equal(LuaKernelIssueKind.TokenNotNumeric, issue.Kind);
    }

    [Fact]
    public void Validate_Uint64_Overflow_Is_OutOfRange_Not_NotNumeric()
    {
        // 20 digits max uint64 is 18446744073709551615; one more digit overflows.
        var issue = Assert.Single(LuaKernelValidator.Validate("addtoken(1, \"99999999999999999999999\")\n"));
        Assert.Equal(LuaKernelIssueKind.TokenOutOfRange, issue.Kind);
    }

    [Fact]
    public void Validate_Max_Uint64_Passes()
    {
        Assert.Empty(LuaKernelValidator.Validate("addtoken(1, \"18446744073709551615\")\n"));
    }

    [Fact]
    public void Validate_AppId_At_Uint32_Boundary()
    {
        Assert.Empty(LuaKernelValidator.Validate("addtoken(4294967295, \"1\")\n"));
        var issue = Assert.Single(LuaKernelValidator.Validate("addtoken(4294967296, \"1\")\n"));
        Assert.Equal(LuaKernelIssueKind.AppIdOutOfRange, issue.Kind);
    }

    [Fact]
    public void Validate_Quoted_AppId_Is_Not_Integer_In_Lua()
    {
        // lua_isinteger("1234") is false — a quoted appid is a kernel no-op.
        var issue = Assert.Single(LuaKernelValidator.Validate("addtoken(\"1234\", \"1\")\n"));
        Assert.Equal(LuaKernelIssueKind.AppIdNotInteger, issue.Kind);
    }

    [Fact]
    public void Validate_Plus_Sign_Rejected_Like_From_Chars()
    {
        // std::from_chars rejects '+' — uint64 decimal is digits only.
        var issue = Assert.Single(LuaKernelValidator.Validate("setStat(1, \"+42\")\n"));
        Assert.Equal(LuaKernelIssueKind.SteamIdNotNumeric, issue.Kind);
    }

    [Fact]
    public void Validate_Commented_Lines_Are_Not_Issues()
    {
        Assert.Empty(LuaKernelValidator.Validate("-- addtoken(1234, \"abc\")\n"));
    }

    [Fact]
    public void Validate_Leading_Zeros_Are_Valid_Decimal()
    {
        // from_chars accepts "007" as 7 — leading zeros are not an error.
        Assert.Empty(LuaKernelValidator.Validate("addtoken(1, \"007\")\n"));
    }

    // ── Catalog truthfulness ──

    [Fact]
    public void Catalog_Promoted_Functions_Are_Executable()
    {
        Assert.Equal(LuaFunctionState.Executable, LuaFunctionCatalog.StateOf("addtoken"));
        Assert.Equal(LuaFunctionState.Executable, LuaFunctionCatalog.StateOf("setstat"));
        Assert.Equal(LuaFunctionState.Executable, LuaFunctionCatalog.StateOf("seteticketurl"));
    }

    [Fact]
    public void Catalog_Ticket_Functions_Stay_Blocked()
    {
        Assert.NotEqual(LuaFunctionState.Executable, LuaFunctionCatalog.StateOf("setappticket"));
        Assert.NotEqual(LuaFunctionState.Executable, LuaFunctionCatalog.StateOf("seteticket"));
        Assert.NotEqual(LuaFunctionState.Executable, LuaFunctionCatalog.StateOf("setlegacycdkey"));
        Assert.False(LuaFunctionCatalog.MayApply("setappticket"));
    }

    [Fact]
    public void Scanner_No_Longer_Reports_Promoted_Calls_As_Restricted()
    {
        var calls = LuaCallScanner.Scan("addtoken(1, \"2\")\nsetStat(1, \"3\")\nseteticketurl(\"https://x\")\n");
        Assert.Empty(calls);
    }

    [Fact]
    public void Scanner_Still_Reports_Ticket_Calls_As_Restricted()
    {
        var calls = LuaCallScanner.Scan("setAppTicket(1, \"deadbeef\")\n");
        var call = Assert.Single(calls);
        Assert.Equal("setappticket", call.Function);
    }
}
