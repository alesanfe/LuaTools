using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LuaTools.Presentation.Services;
using LuaTools.Domain;
using LuaTools.Application.Abstractions;
using LuaTools.Infrastructure.Downloads;
using LuaTools.Domain.Downloads;
using LuaTools.Domain.Lua;
using Microsoft.Win32;

using System.Globalization;
namespace LuaTools.Presentation.ViewModels;

public partial class BuildsViewModel : PagedListViewModel<LuaTileViewModel> {
    // ── Variants (right) ────────────────────────────────────────────

    public ObservableCollection<VariantRowViewModel> Variants { get; } = [];

    /// <summary>The row the user has highlighted. Selecting only STAGES a switch. Apply performs it, so
    /// a stray click can't silently swap which version of a game Steam downloads.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    [NotifyPropertyChangedFor(nameof(CanDelete))]
    [NotifyPropertyChangedFor(nameof(CanRename))]
    private VariantRowViewModel? _selectedVariant;

    /// <summary>Set while a depot switch rebuilds the variant list, so the reselection it causes doesn't
    /// fire its own (spinner-showing) depot reload. The caller does one quiet reload instead.</summary>
    private bool _suppressDepotReload;

    partial void OnSelectedVariantChanged(VariantRowViewModel? value)
    {
        IsRenaming = false;
        // The table describes the SELECTED variant, so a user picking a different one must re-read it.
        if (!_suppressDepotReload) _ = LoadDepotsAsync();
    }

    /// <summary>
    /// True when the selected row IS the live lua, including when the live file is that preset plus
    /// unsaved changes (<see cref="ResolveActiveHash"/> keeps such a row active).
    ///
    /// <para>
    /// Deliberately ONE member rather than the same expression written at each use. The depot table and
    /// <see cref="EditLive"/> both have to answer "is the thing on screen the live file?", and when they
    /// disagreed the table described a preset's pre-edit bytes while edits went to the live file: a depot
    /// toggle wrote, the table reloaded from the stored copy, the switch sprang back, and the next click
    /// asked for the state it already thought it had, which <c>EditLive</c> then discarded as a no-op.
    /// Two clicks, one write, no error.
    /// </para>
    /// </summary>
    private bool SelectionDescribesLive => SelectedVariant is null or { IsActive: true };

    public bool CanApply => SelectedVariant is { IsActive: false };
    public bool CanDelete => SelectedVariant is { IsActive: false };
    public bool CanRename => SelectedVariant is not null;

    [ObservableProperty] private string? _latestBuildLabel;

    /// <summary>
    /// Re-entrancy guard. The capture calls below raise <see cref="LuaVault.VaultChanged"/>, whose handler
    /// calls straight back into here. The inner pass would fill the list, then the outer pass would
    /// resume past its own Clear() and append everything a second time (every build listed twice).
    /// </summary>
    private bool _refreshingVariants;

    /// <summary>Rebuild the switcher from the vault + the live file's hash.</summary>
    private void RefreshVariants()
    {
        if (_refreshingVariants) return;
        _refreshingVariants = true;
        try { RefreshVariantsCore(); }
        finally { _refreshingVariants = false; }
    }

    private void RefreshVariantsCore()
    {
        // DEP-004: a refresh used to snap the selection back to the active variant. Keep whichever
        // row the user had open (by content hash — the only stable key across rebuilds), falling
        // back to active→first only when their row was deleted or never existed.
        string? prevHash = SelectedVariant?.Variant?.Hash;

        Variants.Clear();
        SelectedVariant = null;

        if (ActiveGame is not { } game) return;

        // Point the single Default slot at the live lua before showing anything, so a lua that matches no
        // saved build (a fresh install, a hand edit, another tool) is listed as the Default rather than
        // going unrepresented.
        _vault.SyncDefaultFromLive(game.AppId);
        // Pick up any <appid>_<buildid>.lua the user already dropped in stplug-in. Steam ignores those
        // files, so without this they'd sit there looking installed while doing nothing.
        _vault.AdoptLooseBuildLuas(game.AppId);

        // A dropped-in build lua is inert until it's the <appid>.lua Steam reads. See the method's docs
        // for why this only fires when the game has nothing live at all.
        _vault.ApplyBuildIfNothingLive(game.AppId);

        string? liveHash = _vault.GetActiveHash(game.AppId);
        var stored = _vault.GetVariants(game.AppId);

        // Mid-edit the live bytes match nothing stored. They're a divergence FROM a variant, and that
        // variant is what the user is looking at. Resolve it so the row stays active and selected.
        string? editBase = _vault.GetEditBase(game.AppId);
        string? activeHash = ResolveActiveHash(liveHash, stored, editBase);
        string? pendingHash = !string.Equals(activeHash, liveHash) ? activeHash : null;

        // Live matches a stored variant exactly, so nothing is pending. Drop any edit base still on
        // record. Only Apply/SaveText/UpdateVariant clear it otherwise, so undoing an edit by hand (toggle
        // a depot off, then on) left the header offering "Save to <preset>" with nothing left to save.
        if (pendingHash is null && editBase is not null) _vault.SetEditBase(game.AppId, null);

        foreach (var v in stored)
            Variants.Add(new VariantRowViewModel(v)
            {
                IsActive = string.Equals(v.Hash, activeHash),
                HasPendingEdit = string.Equals(v.Hash, pendingHash),
            });

        SelectedVariant = Variants.FirstOrDefault(v => string.Equals(v.Hash, prevHash))
            ?? Variants.FirstOrDefault(v => v.IsActive)
            ?? Variants.FirstOrDefault();

        string? badge = BadgeFor(game.AppId);
        foreach (var g in _allGames.Where(g => g.AppId == game.AppId)) g.VariantBadge = badge;

        // Computed from the vault, so they only change when it does.
        OnPropertyChanged(nameof(EditBaseVariant));
        OnPropertyChanged(nameof(HasEditBase));
        OnPropertyChanged(nameof(SaveInPlaceLabel));
    }

    /// <summary>
    /// Which stored variant the switcher should treat as live.
    ///
    /// <para>
    /// Usually just "the one whose bytes match the live lua". The case worth naming is an edit in
    /// progress: writing to the live file makes it match NOTHING (the variant it came from still holds
    /// its pre-edit bytes under its old content hash), so the answer has to be the variant it diverged
    /// FROM: recorded as the edit base. Returning null there instead meant no row was active, the
    /// selection fell through to whatever sorted first (the Default, which
    /// <see cref="LuaVault.SyncDefaultFromLive"/> re-captures so it usually is), and the user was moved
    /// off the build they were editing mid-edit. Taking the next depot toggle with them, into the
    /// Default's stored copy.
    /// </para>
    ///
    /// <para>Pure and static so it can be tested without the eight services the page needs.</para>
    /// </summary>
    internal static string? ResolveActiveHash(
        string? liveHash, IReadOnlyList<LuaVariant> stored, string? editBase)
    {
        if (liveHash is null) return null;                              // nothing installed
        if (stored.Any(v => string.Equals(v.Hash, liveHash))) return liveHash;       // ordinary case

        // Diverged. Fall back to the live hash when there's no usable base, no row matches, which is
        // the honest answer, and it must not throw. After a SyncDefaultFromLive this shouldn't arise.
        return editBase is not null && stored.Any(v => string.Equals(v.Hash, editBase)) ? editBase : liveHash;
    }

    /// <summary>Copy the selected variant over stplug-in\&lt;appid&gt;.lua, then offer a Steam restart.</summary>
    [RelayCommand]
    private void Apply()
    {
        if (ActiveGame is not { } game || SelectedVariant?.Variant is not { } variant) return;

        if (!_vault.Apply(game.AppId, variant))
        {
            _toast.ShowError(Resources.Strings.Builds_Title, Resources.Strings.Builds_Apply_Failed);
            return;
        }

        // UX-001 "from cache": the apply never passed through the download pump — record it so the
        // history shows where the live lua actually came from (vault, hash verified).
        string? live = _vault.LivePath(game.AppId);
        _queue.RecordLocalApply(
            game.AppId,
            string.IsNullOrWhiteSpace(game.Name) ? game.AppId.ToString(CultureInfo.InvariantCulture) : game.Name,
            LuaVariantDisplay.Label(variant),
            live is not null && _fs.FileExists(live) ? _fs.GetFileLength(live) : 0,
            live);

        RefreshVariants();
        _toast.Show(Resources.Strings.Builds_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Apply_Done, LuaVariantDisplay.Label(variant)));
    }

    [RelayCommand]
    private async Task DeleteVariantAsync()
    {
        if (ActiveGame is not { } game || SelectedVariant?.Variant is not { } variant) return;

        if (!await _dialogs.ConfirmAsync(
                Resources.Strings.Builds_Delete_Title,
                string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Delete_Body, LuaVariantDisplay.Label(variant)),
                Resources.Strings.Dialog_Yes, Resources.Strings.Dialog_No,
                isDestructive: true))
            return;

        if (_vault.Delete(game.AppId, variant.Hash)) RefreshVariants();
    }

    // ── Rename ──────────────────────────────────────────────────────

    [ObservableProperty] private bool _isRenaming;
    [ObservableProperty] private string _renameText = "";

    [RelayCommand]
    private void StartRename()
    {
        if (SelectedVariant?.Variant is not { } v) return;
        RenameText = v.Label ?? LuaVariantDisplay.Label(v);
        IsRenaming = true;
    }

    /// <summary>Save the new name. Only sets the label. The build id and file are untouched, so a
    /// renamed build still knows which build it is. UX-UNDO: a real change pushes an undo op —
    /// Ctrl+Z restores the previous label, Ctrl+Y re-applies the new one.</summary>
    [RelayCommand]
    private void CommitRename()
    {
        if (ActiveGame is { } game && SelectedVariant?.Variant is { } v)
        {
            string? oldLabel = v.Label;
            string? newLabel = string.IsNullOrWhiteSpace(RenameText) ? null : RenameText.Trim();
            if (!string.Equals(oldLabel, newLabel, StringComparison.Ordinal))
            {
                long appId = game.AppId;
                string hash = v.Hash;
                _vault.Rename(appId, hash, RenameText);
                _undo.Push(new LuaTools.Application.Undo.UndoableOperation(
                    Resources.Strings.Builds_Action_Rename,
                    () => _vault.Rename(appId, hash, oldLabel),
                    () => _vault.Rename(appId, hash, newLabel)));
            }
        }
        IsRenaming = false;
        RefreshVariants();
    }

    [RelayCommand]
    private void CancelRename() => IsRenaming = false;

    // ── Editor ──────────────────────────────────────────────────────

    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _editorText = "";

    /// <summary>Edit the LIVE lua (what Steam actually reads), not the selected variant. Editing a
    /// stored copy the user isn't running would be a confusing no-op.</summary>
    [RelayCommand]
    private void Edit()
    {
        if (ActiveGame is not { } game) return;
        EditorText = _vault.ReadLiveText(game.AppId);
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditing = false;
        EditorText = "";
    }

    /// <summary>Write the editor's text to stplug-in and store it. Updating the build it came from
    /// when there is one, else letting the Default slot pick the new bytes up (see
    /// <see cref="SaveInPlace"/>).</summary>
    [RelayCommand]
    private void SaveEdit()
    {
        if (ActiveGame is not { } game) return;

        RememberEditBase(game.AppId);
        if (!_vault.WriteLive(game.AppId, EditorText))
        {
            _toast.ShowError(Resources.Strings.Builds_Title, Resources.Strings.Builds_Save_Failed);
            return;
        }

        IsEditing = false;
        SaveInPlace();
    }

    /// <summary>
    /// Put the live lua back into the variant it was edited from, keeping that variant's name and build
    /// id. With no base (the edit started from the Default) there is nothing to save: the Default
    /// tracks the live lua, so syncing the slot IS the save. "Save as preset" stays available as its own
    /// button for when the user wants to keep a named copy.
    /// </summary>
    [RelayCommand]
    private void SaveInPlace()
    {
        if (ActiveGame is not { } game) return;

        string? baseHash = _vault.GetEditBase(game.AppId);
        if (baseHash is null) { _vault.SyncDefaultFromLive(game.AppId); return; }

        // Saving doesn't change a single byte of the live lua (it just gives it a home), so the depot
        // table is already correct. UpdateVariant raises VaultChanged, so suppress across it too.
        LuaVariant? updated;
        _suppressDepotReload = true;
        try
        {
            updated = _vault.UpdateVariant(game.AppId, baseHash, _vault.ReadLiveText(game.AppId));
            if (updated is not null)
            {
                RefreshVariants();
                SelectedVariant = Variants.FirstOrDefault(v => string.Equals(v.Hash, updated.Hash)) ?? SelectedVariant;
            }
        }
        finally { _suppressDepotReload = false; }

        if (updated is null) { SaveAsPreset(); return; } // base vanished. Don't lose the edit

        _ = LoadDepotsAsync(quiet: true);
        _toast.Show(Resources.Strings.Builds_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Save_Updated, LuaVariantDisplay.Label(updated)));
    }

    /// <summary>The variant Save would overwrite, for the button's label. Null → Save makes a new preset.</summary>
    public LuaVariant? EditBaseVariant =>
        ActiveGame is { } g && _vault.GetEditBase(g.AppId) is { } h
            ? _vault.GetVariants(g.AppId).FirstOrDefault(v => string.Equals(v.Hash, h))
            : null;

    public bool HasEditBase => EditBaseVariant is not null;

    /// <summary>e.g. Save to “Build 24410208”. Names the target so an overwrite is never a surprise.</summary>
    public string SaveInPlaceLabel => EditBaseVariant is { } v
        ? string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Action_SaveTo, LuaVariantDisplay.Label(v))
        : Resources.Strings.Builds_Action_SaveAsPreset;

    /// <summary>Store the edits as a named preset WITHOUT touching what Steam is running.</summary>
    [RelayCommand]
    private void SaveAsPreset()
    {
        if (ActiveGame is not { } game) return;

        string text = IsEditing ? EditorText : _vault.ReadLiveText(game.AppId);
        if (string.IsNullOrWhiteSpace(text)) return;

        var saved = _vault.SaveText(game.AppId, text, null);
        if (saved is null)
        {
            _toast.ShowError(Resources.Strings.Builds_Title, Resources.Strings.Builds_Save_Failed);
            return;
        }

        IsEditing = false;
        RefreshVariants();
        SelectedVariant = Variants.FirstOrDefault(v => string.Equals(v.Hash, saved.Hash)) ?? SelectedVariant;
        _toast.Show(Resources.Strings.Builds_Title, Resources.Strings.Builds_Preset_Saved);
    }

    // ── DEP-003: secondary variant actions ──────────────────────────

    /// <summary>Duplicate the selected variant as a new preset carrying an exact copy of its lua.</summary>
    [RelayCommand]
    private void DuplicateVariant()
    {
        if (ActiveGame is not { } game || SelectedVariant?.Variant is not { } v) return;

        string text = _vault.ReadText(game.AppId, v.Hash);
        if (string.IsNullOrWhiteSpace(text)) return;

        var saved = _vault.SaveText(game.AppId, text,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Duplicate_Label, LuaVariantDisplay.Label(v)));
        if (saved is null)
        {
            _toast.ShowError(Resources.Strings.Builds_Title, Resources.Strings.Builds_Save_Failed);
            return;
        }

        RefreshVariants();
        SelectedVariant = Variants.FirstOrDefault(x => string.Equals(x.Hash, saved.Hash)) ?? SelectedVariant;
        _toast.Show(Resources.Strings.Builds_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Duplicate_Done, LuaVariantDisplay.Label(v)));
    }

    /// <summary>Export the selected variant's lua to a user-chosen file (share/backup).</summary>
    [RelayCommand]
    private void ExportVariant()
    {
        if (ActiveGame is not { } game || SelectedVariant?.Variant is not { } v) return;

        string text = _vault.ReadText(game.AppId, v.Hash);
        if (string.IsNullOrWhiteSpace(text)) return;

        var path = _dialogs.PickSaveFile(null, "Lua (*.lua)|*.lua", $"{game.AppId}.lua");
        if (path is null) return;

        try
        {
            _fs.WriteAllText(path, text);
            _toast.Show(Resources.Strings.Builds_Title,
                string.Format(Resources.Strings.Builds_Export_Done, path));
        }
        catch (Exception)
        {
            _toast.ShowError(Resources.Strings.Builds_Title, Resources.Strings.Builds_Save_Failed);
        }
    }

    /// <summary>Parse the selected variant and report what it actually declares — depot/DLC
    /// entries, active manifest pins, disabled lines. A null parse = unreadable lua.</summary>
    [RelayCommand]
    private void ValidateVariant()
    {
        if (ActiveGame is not { } game || SelectedVariant?.Variant is not { } v) return;

        string text = _vault.ReadText(game.AppId, v.Hash);
        var lua = string.IsNullOrWhiteSpace(text) ? null : LuaFileParser.ParseText(text, game.AppId);

        if (lua is null || lua.Entries.Count == 0 && lua.DisabledEntries.Count == 0)
        {
            _toast.Show(Resources.Strings.Builds_Title, Resources.Strings.Builds_Validate_Invalid, error: true);
            return;
        }

        _toast.Show(Resources.Strings.Builds_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Validate_Report,
                lua.Entries.Count, lua.ActivePins.Count, lua.DisabledEntries.Count));
    }

    /// <summary>DEP-001: import a .lua file from disk as a preset for the active game.
    /// Parse-checks first — a file the parser can't read never lands in the vault.</summary>
    [RelayCommand]
    private void ImportVariant()
    {
        if (ActiveGame is not { } game) return;
        var path = _dialogs.PickOpenFile(Resources.Strings.Builds_Import_Title,
            Resources.Strings.Builds_Import_Filter);
        if (path is null) return;

        string text;
        try { text = _fs.ReadAllText(path); }
        catch (Exception)
        {
            _toast.Show(Resources.Strings.Builds_Title, Resources.Strings.Builds_Validate_Invalid, error: true);
            return;
        }
        var lua = LuaFileParser.ParseText(text, game.AppId);
        if (lua is null || (lua.Entries.Count == 0 && lua.DisabledEntries.Count == 0))
        {
            _toast.Show(Resources.Strings.Builds_Title, Resources.Strings.Builds_Validate_Invalid, error: true);
            return;
        }

        if (_vault.Capture(game.AppId, path, LuaVariantKind.Preset, source: "import") is not { } v)
        {
            _toast.Show(Resources.Strings.Builds_Title, Resources.Strings.Builds_Validate_Invalid, error: true);
            return;
        }
        RefreshVariants();
        _toast.Show(Resources.Strings.Builds_Title,
            string.Format(CultureInfo.CurrentCulture, Resources.Strings.Builds_Import_Done,
                LuaVariantDisplay.Label(v)));
    }
}
