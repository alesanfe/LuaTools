using LuaTools.Application.Abstractions;
using LuaTools.Domain.AppInfo;
using Xunit;

namespace LuaTools.Tests;

/// <summary>
/// LT-ACF-004: <see cref="ManifestChangeText"/> renders <see cref="ExternalManifestChange"/>s
/// into notification lines — each kind hits its own string key, nameless apps fall back to the
/// appid, and big batches cap at <see cref="ManifestChangeText.MaxLines"/> + an overflow note.
/// NullAppStrings echoes the key name, so assertions check WHICH key fired, not the wording.
/// </summary>
public sealed class ManifestChangeTextTests
{
    private static ExternalManifestChange Change(ManifestChangeKind kind, string? name = "Game", long appId = 570) =>
        new(kind, appId, name, null, null);

    [Theory]
    [InlineData(ManifestChangeKind.Added, "ManifestWatch_Added(Game)")]
    [InlineData(ManifestChangeKind.Removed, "ManifestWatch_Removed(Game)")]
    [InlineData(ManifestChangeKind.BuildUpdated, "ManifestWatch_BuildUpdated(Game)")]
    [InlineData(ManifestChangeKind.InstallDirMoved, "ManifestWatch_InstallDirMoved(Game)")]
    [InlineData(ManifestChangeKind.DepotsChanged, "ManifestWatch_DepotsChanged(Game)")]
    [InlineData(ManifestChangeKind.StateChanged, "ManifestWatch_StateChanged(Game)")]
    public void Localize_EachKind_UsesItsKey(ManifestChangeKind kind, string expected) =>
        Assert.Equal(expected, ManifestChangeText.Localize(Change(kind)));

    [Fact]
    public void Localize_NullName_FallsBackToAppId() =>
        Assert.Equal("ManifestWatch_Added(570)",
            ManifestChangeText.Localize(Change(ManifestChangeKind.Added, name: null)));

    [Fact]
    public void Summarize_UnderCap_JoinsLinesWithoutOverflow() =>
        Assert.Equal("ManifestWatch_Added(A)\nManifestWatch_Removed(B)",
            ManifestChangeText.Summarize([
                Change(ManifestChangeKind.Added, "A"),
                Change(ManifestChangeKind.Removed, "B")]));

    [Fact]
    public void Summarize_OverCap_TruncatesWithOverflowCount()
    {
        var changes = Enumerable.Range(0, ManifestChangeText.MaxLines + 3)
            .Select(i => Change(ManifestChangeKind.Added, $"G{i}")).ToList();
        var lines = ManifestChangeText.Summarize(changes).Split('\n');
        Assert.Equal(ManifestChangeText.MaxLines + 1, lines.Length);
        Assert.Equal("ManifestWatch_More(3)", lines[^1]);
    }
}
