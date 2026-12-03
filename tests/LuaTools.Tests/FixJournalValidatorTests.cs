using LuaTools.Domain;
using LuaTools.Infrastructure.Platform;
using Xunit;

namespace LuaTools.Tests;

/// <summary>Paranoid matrix for the reversible-fix revert planner (ADR-0018 slice 4). Every check
/// exists because the reference implementation documents the failure it prevents.</summary>
public sealed class FixJournalValidatorTests
{
    private const string HBefore = "aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00aa00";
    private const string HAfter = "bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11bb11";
    private const string HUser = "cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22cc22";

    private static FixJournal Journal(params FixJournalEntry[] files) =>
        new() { AppId = 480, FixId = "fix-1", AppliedAt = "2026-01-01T00:00:00Z", Files = [.. files] };

    private static FixJournalEntry Modified(string rel) =>
        new() { RelativePath = rel, Action = "modified", BackupPath = "fix-1/" + rel + ".bak", HashBefore = HBefore, HashAfter = HAfter };

    private static FixJournalEntry Added(string rel) =>
        new() { RelativePath = rel, Action = "added", HashAfter = HAfter };

    // canonical happy-state filesystem: targets carry post-fix content, backups carry pre-fix
    private static Func<string, string?> HappyTargets(string rel) =>
        path => path == rel ? HAfter : null;

    [Fact]
    public void Happy_Path_Reverts_Modified_And_Added()
    {
        var journal = Journal(Modified("bin/game.dll"), Added("bin/patch.asi"));
        var (plan, error) = FixJournalValidator.PlanRevert(
            journal,
            fileExists: _ => true,
            hashOfFile: path => path == "bin/game.dll" ? HAfter : HAfter,
            hashOfBackup: _ => HBefore);

        Assert.Null(error);
        Assert.NotNull(plan);
        Assert.Equal(2, plan!.Count);
        Assert.True(plan[0].RestoreBackup);
        Assert.False(plan[1].RestoreBackup);
    }

    [Fact]
    public void User_Modified_File_Refuses_The_Whole_Revert()
    {
        // the user edited the file after the fix — reverting would destroy their data
        var journal = Journal(Modified("bin/game.dll"));
        var (plan, error) = FixJournalValidator.PlanRevert(
            journal, _ => true, _ => HUser, _ => HBefore);

        Assert.Null(plan);
        Assert.Contains("changed since applying", error);
    }

    [Fact]
    public void Pre_Fix_Content_Also_Allows_Revert()
    {
        // file already matches the pre-fix hash (user reverted by hand) — still safe to proceed
        var journal = Journal(Modified("bin/game.dll"));
        var (plan, error) = FixJournalValidator.PlanRevert(
            journal, _ => true, _ => HBefore, _ => HBefore);

        Assert.Null(error);
        Assert.NotNull(plan);
    }

    [Fact]
    public void Swapped_Backup_Fails_Its_Hash_Check()
    {
        var journal = Journal(Modified("bin/game.dll"));
        var (plan, error) = FixJournalValidator.PlanRevert(
            journal, _ => true, _ => HAfter, _ => HUser); // backup content is wrong

        Assert.Null(plan);
        Assert.Contains("hash check", error);
    }

    [Fact]
    public void Missing_Backup_Is_An_Error_Not_A_Skip()
    {
        var journal = Journal(Modified("bin/game.dll"));
        var (plan, error) = FixJournalValidator.PlanRevert(
            journal, _ => true, _ => HAfter, _ => null);

        Assert.Null(plan);
        Assert.Contains("missing", error);
    }

    [Fact]
    public void Traversal_In_Journal_Is_Rejected()
    {
        var journal = Journal(Added("../../evil.dll"));
        var (plan, error) = FixJournalValidator.PlanRevert(journal, _ => false, _ => null, _ => null);

        Assert.Null(plan);
        Assert.Contains("Unsafe path", error);
    }

    [Fact]
    public void Mixed_Separator_Traversal_Is_Rejected()
    {
        Assert.False(FixJournalValidator.IsSafeRelativePath("..\\x/.."));
        Assert.False(FixJournalValidator.IsSafeRelativePath("a//b"));
        Assert.False(FixJournalValidator.IsSafeRelativePath("/abs/path"));
        Assert.False(FixJournalValidator.IsSafeRelativePath("c:/win"));
        Assert.True(FixJournalValidator.IsSafeRelativePath("bin/sub/file.dll"));
    }

    [Fact]
    public void Duplicate_Paths_Are_Rejected()
    {
        var journal = Journal(Added("a.dll"), Added("a.dll"));
        var (plan, error) = FixJournalValidator.PlanRevert(journal, _ => false, _ => null, _ => null);

        Assert.Null(plan);
        Assert.Contains("Duplicate", error);
    }

    [Fact]
    public void Foreign_Journal_Never_Drives_Deletions()
    {
        var journal = Journal(Added("a.dll"));
        Assert.NotNull(FixJournalValidator.ValidateOwnership(journal, 999, "fix-1"));
        Assert.NotNull(FixJournalValidator.ValidateOwnership(journal, 480, "other-fix"));
        Assert.Null(FixJournalValidator.ValidateOwnership(journal, 480, "fix-1"));
    }

    [Fact]
    public void Added_File_Edited_By_User_Is_Protected()
    {
        var journal = Journal(Added("bin/patch.asi"));
        var (plan, error) = FixJournalValidator.PlanRevert(
            journal, _ => true, _ => HUser, _ => null); // user edited the added file

        Assert.Null(plan);
        Assert.Contains("changed since applying", error);
    }
}
