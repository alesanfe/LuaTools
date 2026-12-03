using System.IO;
using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Matrix tests for the ported Linux depot-key merge (ADR-0018 slice 2). Pure text in,
/// pure plan out — the IO shell (backup/write/steam-running guard) is a separate thin layer.</summary>
public sealed class LinuxDepotKeySyncTests
{
    private const string Key64 = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static string Vdf(string inner, string nl = "\n") =>
        "\"InstallConfigStore\"" + nl + "{" + nl + "\t\"Software\"" + nl + "\t{" + nl +
        "\t\t\"depots\"" + nl + "\t\t{" + inner + nl + "\t\t}" + nl + "\t}" + nl + "}";

    private static Dictionary<string, string> Keys(params string[] ids)
    {
        var d = new Dictionary<string, string>();
        foreach (var id in ids) d[id] = Key64;
        return d;
    }

    private static string ExistingEntry(string id, string key) =>
        "\n\t\t\"" + id + "\"\n\t\t{\n\t\t\t\"DecryptionKey\"\t\"" + key + "\"\n\t\t}";

    [Fact]
    public void Missing_Key_Is_Inserted_Inside_The_Depots_Block()
    {
        var plan = LinuxDepotKeySync.Plan(Vdf(""), Keys("123456"));

        Assert.True(plan.Success);
        Assert.Equal(1, plan.Added);
        Assert.NotNull(plan.ModifiedText);
        Assert.Contains("\"123456\"", plan.ModifiedText);
        Assert.Contains("\"DecryptionKey\"\t\"" + Key64 + "\"", plan.ModifiedText);
        // insertion must land BEFORE the depots closing brace — the key sits inside the block
        int depotsClose = plan.ModifiedText!.IndexOf("\t\t}", StringComparison.Ordinal);
        int keyPos = plan.ModifiedText.IndexOf("\"123456\"", StringComparison.Ordinal);
        Assert.True(keyPos < depotsClose);
    }

    [Fact]
    public void Existing_Same_Key_Counts_As_Already_And_Writes_Nothing()
    {
        var plan = LinuxDepotKeySync.Plan(Vdf(ExistingEntry("123456", Key64)), Keys("123456"));

        Assert.True(plan.Success);
        Assert.Equal(0, plan.Added);
        Assert.Equal(1, plan.AlreadyPresent);
        Assert.Null(plan.ModifiedText);
    }

    [Fact]
    public void Conflicting_Key_Aborts_The_Whole_Merge()
    {
        var keys = Keys("123456", "999999"); // even the non-conflicting one must not land
        var plan = LinuxDepotKeySync.Plan(Vdf(ExistingEntry("123456", "ffffaaaa")), keys);

        Assert.False(plan.Success);
        Assert.Contains("conflict", plan.Error);
        Assert.Null(plan.ModifiedText);
    }

    [Fact]
    public void Missing_Depots_Block_Is_A_Clean_Error()
    {
        var plan = LinuxDepotKeySync.Plan("\"x\"\n{\n}", Keys("1"));

        Assert.False(plan.Success);
        Assert.Contains("depots", plan.Error);
    }

    [Fact]
    public void Crlf_Files_Keep_Crlf_In_The_Insertion()
    {
        var plan = LinuxDepotKeySync.Plan(Vdf("", "\r\n"), Keys("123456"));

        Assert.True(plan.Success);
        Assert.Contains("\r\n\t\t\"123456\"", plan.ModifiedText);
    }

    [Fact]
    public void Unclosed_Block_Throws_Rather_Than_Corrupting()
    {
        Assert.Throws<InvalidDataException>(() =>
            LinuxDepotKeySync.Plan("\"depots\" { \"1\" { ", Keys("1")));
    }

    [Fact]
    public void Comments_And_Escaped_Quotes_Do_Not_Confuse_The_Tokenizer()
    {
        var text = "// comment with depots { fake\n\"depots\"\n{\n\"name\" \"val\\\"ue\"\n}";
        var plan = LinuxDepotKeySync.Plan(text, Keys("1"));

        Assert.True(plan.Success); // the real depots block is found, not the comment decoy
        Assert.Equal(1, plan.Added);
    }
}
