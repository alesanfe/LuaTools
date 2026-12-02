using Xunit;

namespace LuaTools.Tests;

/// <summary>LT-ACF-001: the text-VDF parser must preserve everything it doesn't understand —
/// ordering, duplicates, casing, unknown subtrees — and fail loudly on structural corruption.</summary>
public class TextVdfTests
{
    [Fact]
    public void Parses_Nested_Structure()
    {
        var root = TextVdf.Parse("""
            "AppState"
            {
                "appid"		"620"
                "InstalledDepots"
                {
                    "621"
                    {
                        "manifest"		"111"
                    }
                }
            }
            """);

        var app = root.GetTable("AppState");
        Assert.NotNull(app);
        Assert.Equal("620", app!.GetText("appid"));
        Assert.Equal("111", app.GetTable("InstalledDepots")!.GetTable("621")!.GetText("manifest"));
    }

    [Fact]
    public void RoundTrip_Preserves_Semantics()
    {
        const string src = """
            "AppState"
            {
                "appid"		"620"
                "MixedCase"		"v"
                "dup"		"1"
                "dup"		"2"
                "table"		{ "inner"	"x" }
            }
            """;
        var once = TextVdf.Parse(src);
        var twice = TextVdf.Parse(once.Write());
        Assert.True(once.SemanticsEqual(twice));

        // Ordered duplicate keys survive identically — index 2/3, values "1" then "2".
        var items = once.GetTable("AppState")!.Items;
        Assert.Equal("dup", items[2].Name);
        Assert.Equal("dup", items[3].Name);
        Assert.Equal("1", items[2].Text);
        Assert.Equal("2", items[3].Text);
    }

    [Fact]
    public void Skips_Comments_And_Blank_Lines()
    {
        var root = TextVdf.Parse("""
            // libraryfolders.vdf style comment
            "libraryfolders"
            {
                // inline comment between entries
                "0"
                {
                    "path"		"D:\\Steam"
                }
            }
            """);
        Assert.Equal("D:\\Steam", root.GetTable("libraryfolders")!.GetTable("0")!.GetText("path"));
    }

    [Fact]
    public void Unescapes_Backslash_And_Quote()
    {
        var root = TextVdf.Parse(""" "k" { "path"		"C:\\a\\b" "q"		"say \"hi\"" } """);
        var k = root.GetTable("k")!;
        Assert.Equal(@"C:\a\b", k.GetText("path"));
        Assert.Equal("say \"hi\"", k.GetText("q"));
        // And re-serializes escaped, semantically equal.
        Assert.True(k.SemanticsEqual(TextVdf.Parse(root.Write()).GetTable("k")));
    }

    [Fact]
    public void Unknown_Escape_RoundTrips_Verbatim()
    {
        // A foreign escape Steam didn't write stays exactly "\x" — never silently dropped.
        var root = TextVdf.Parse(""" "k" { "v"		"a\tb" } """);
        Assert.Equal("a\\tb", root.GetTable("k")!.GetText("v"));
        var again = TextVdf.Parse(root.Write());
        Assert.Equal("a\\tb", again.GetTable("k")!.GetText("v"));
    }

    [Theory]
    [InlineData("\"k\" { \"v\" \"1\"")]               // unbalanced: missing closing brace
    [InlineData("\"k\" { \"v\" \"1\" } }")]           // stray '}' at top level
    [InlineData("\"k\" { \"v\" \"unterminated")]      // EOF inside a string
    public void Throws_On_Structural_Corruption(string bad) =>
        Assert.Throws<AcfFormatException>(() => TextVdf.Parse(bad));

    [Fact]
    public void Find_Is_CaseInsensitive_But_Keeps_Original_Casing()
    {
        var root = TextVdf.Parse("\"AppState\" { \"LastUpdated\"		\"9\" }");
        Assert.Equal("9", root.GetTable("appstate")!.GetText("lastupdated"));
        Assert.Equal("LastUpdated", root.GetTable("APPSTATE")!.Items[0].Name);
    }

    [Fact]
    public void Diff_Reports_Add_Change_Remove()
    {
        var before = TextVdf.Parse("\"a\" { \"x\" \"1\" \"y\" \"2\" \"gone\" \"g\" }");
        var after = TextVdf.Parse("\"a\" { \"x\" \"1\" \"y\" \"3\" \"new\" \"n\" }");
        var changes = TextVdf.Diff(before.GetTable("a")!, after.GetTable("a")!);
        Assert.Equal(["~ y", "- gone", "+ new"], changes);
    }

    [Fact]
    public void Diff_Middle_Removal_Reports_Only_The_Removed_Key()
    {
        var before = TextVdf.Parse("\"a\" { \"x\" \"1\" \"y\" \"2\" \"z\" \"3\" }");
        var after = TextVdf.Parse("\"a\" { \"x\" \"1\" \"z\" \"3\" }");
        Assert.Equal(["- y"], TextVdf.Diff(before.GetTable("a")!, after.GetTable("a")!));
    }

    [Fact]
    public void SetText_Empty_Removes_Key()
    {
        var t = new TextVdf();
        t.SetText("k", "v");
        Assert.Equal("v", t.GetText("k"));
        t.SetText("k", "");
        Assert.Null(t.GetText("k"));
    }
}
