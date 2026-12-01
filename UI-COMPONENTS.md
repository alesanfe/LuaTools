# Internal UI component catalog (TECH-003)

The app has no XAML designer gallery, so this doc is the reference for the shared
building blocks. Use them instead of inventing a fourth copy.

## Tokens (`App.xaml` — TECH-002)

| Key | Value | Use |
|---|---|---|
| `AccentBrush` | `#a78bfa` | links, accent chips, focused actions |
| `MutedTextBrush` | `#9ca3af` | secondary text (WCAG-AA on `#1c1c22`) |
| `BodyTextBrush` | `#d1d5db` | primary content text |
| `CardBgBrush` / `CardBorderBrush` | `#0DFFFFFF` / `#14FFFFFF` | card fills/borders |
| `SubtleBgBrush` / `SubtleBorderBrush` | `#08FFFFFF` / `#12FFFFFF` | inner panels, lighter sections |
| `HoverBgBrush` | `#14FFFFFF` | row hover highlight |
| `CardBorderStrongBrush` | `#1FFFFFFF` | heavier card borders |
| `HeadingTextBrush` | `#e5e7eb` | near-white titles |
| `AccentLightBrush` | `#c4b5fd` | light accent text (chips) |
| `ChipBgBrush` | `#2a2440` | chip background |
| `FlyoutBgBrush` | `#1c1c22` | detail flyout panel |
| `ScrimBrush` | `#80000000` | flyout dim |
| `FaintTextBrush` | `#4b5563` | placeholder icons |
| `SuccessBrush` / `WarningBrush` / `DangerBrush` / `InfoBrush` | `#34d399` / `#f0a868` / `#f87171` / `#a78bfa` | semantic statuses — informational = accent (Fluent convention) |
| `MediaSlotBrush` | `#11FFFFFF` | cover/thumb slots |
| `AccentWashBrush` | `#207c3aed` | drag-over washes |

Status colors live in `DownloadStatusVisual` (Ok green / Failed red / Cancelled,
Retrying amber / muted greys) — reuse it before picking ad-hoc hex values.
Alpha-tinted variants (`#14a78bfa`, `#33FFFFFF`…) stay literal on purpose: they
are per-effect overlays, not palette members.

**WPF-UI accent retint (UI-0101).** The `SystemAccent*`/`AccentFill*` keys
declared here only win app-scope lookups — WPF-UI 4.x templates resolve through
`UiApplication.Current.Resources`, a *different* dictionary. `App.ApplyVioletAccent()`
therefore calls `ApplicationAccentColorManager.Apply(...)` at startup to retint
the stock control chrome (nav pill, ListBox selection, primary buttons, progress)
to the same violet; without it every WPF-UI surface stays stock blue. The runtime
ramp keeps fills dark (violet-600 hover / 700 rest / 800 press) because the vendor
pairs accent fills with the regular `TextFill*` brushes — white in dark theme;
`AccentRampTests` gates every accent fill ≥ 4.5:1 against it. `AccentTextFill*`
is re-lightened after `Apply()` since accent-colored text on mica needs the
light ramp. If you change the ramp, change both places.

### Shape / type / spacing (TECH-002)

| Key | Value | Use |
|---|---|---|
| `RadiusBadge` | 4 | small pills, badges, inner boxes |
| `RadiusChip` | 6 | chips, tag pills |
| `RadiusCard` | 8 | cards, feature rows, thumbnails |
| `RadiusPill` | 10 | filter/provider chips, soft pills |
| `RadiusPanel` | 12 | flyout cards, main panels |
| `RadiusModal` | 14 | centered modals (onboarding) |
| `RadiusThumb` | 3 | mini cover thumbnails (46×22 slots) |
| `RadiusMediaTop` | 10,10,0,0 | media strip inside a `RadiusPill` card |
| `RadiusCardInnerTop` | 7,7,0,0 | media strip inside a `RadiusCard` (bordered) card |
| `RadiusCircle` | 999 | circular avatars |
| `FontCaption` | 10.5 | badges, timestamps, meta lines |
| `FontSmall` | 11.5 | secondary labels, hints |
| `FontBody` | 12.5 | body text, row content |
| `FontEmphasis` | 13 | emphasized labels, card titles |
| `FontSection` | 14 | section headers |
| `FontTitle` | 16 | page/flyout titles |
| `FontDisplay` | 22 | big page headers |
| `FontHero` | 34 | ghost placeholder glyph in big media slots |
| `SpaceXs..SpaceXl` | 4/6/8/12/14 | margin steps (compose two per Margin) |
| `PageMargin` | `8,16,16,8` | full-width page root margin |
| `PageScrollMargin` | `8,16,16,24` | scrolling form-page column margin (extra bottom) |
| `PageContentMaxWidth` | `760` | constrained column width (`FormPageColumn`) |
| `PageContentTopMargin` | `0,14,0,0` | header→content gap (built into `PageSearchBox`) |
| `SectionTopMargin` | `0,18,0,0` | gap between sibling sections/cards in a page column |
| `PanelContentPadding` | `20` | inner content margin of flyout panels and modal cards |

Residual literals: only glyph font sizes (20/26/28/42) remain — deliberate
one-offs ratcheted by `scripts/check-ui-debt.py`. Off-scale font literals
(9.5/10/11/12/15/17) are drift — migrate toward the ramp when touching a view
rather than adding a new step.

Header styles (`TextBlock`): `SectionHeader` is the muted label above a settings/
plugin-style card group (built-in `Margin 0,24,0,8`); `ContentHeader` is its
brighter sibling for content sections — featured strips, flyout "Acciones" —
body-colored so it reads as a title, margin left to the
layout. Pick by semantics; never restyle the same recipe inline.

## Converters (`App.xaml`)

`BoolToVis`, `InverseBool`, `InverseBoolToVis`, `NullToCollapsed`,
`StatusToBrush`, `ImagePathToSource`, `EqualityMulti`, `MinHeightToVis`,
`FilterOptionDisplay`.

## Behaviors

- `TrimmedTooltip` (`src/LuaTools.Presentation.Wpf/TrimmedTooltip.cs`): attached property —
  tooltip only when the text actually truncates. Apply to every
  `TextTrimming=CharacterEllipsis` name/title **without** an explicit `ToolTip` (the
  behavior owns the `ToolTip` property and would stomp it).
- `DismissOnClick.Command` (`DismissOnClick.cs`): attached — a transparent scrim layer
  that executes the bound `ICommand` on click. Replaces per-view `Scrim_Click` handlers.
- `DismissOnEscape.Command`/`IsOpen` (`DismissOnEscape.cs`): attached — Escape executes
  the bound `ICommand` only while `IsOpen` is bound true. Replaces per-view
  `PreviewKeyDown` blocks.
- `VisualTree` (`VisualTree.cs`): internal statics — `FindDescendant<T>(root, pred?)`,
  `FindAncestor<T>(cur, pred?)`, `Descendants(root)` (DFS = tab order), and
  `ScrollToTop(root)` (Background-priority dispatch; the VSTHRD001 suppression lives
  there once). Every paged view wires `vm.ScrollToTop = () => VisualTree.ScrollToTop(list)`.

## Shared surface / control recipes (`App.xaml`)

App-level styles extracted from repeated inline chrome. Override locally (attributes or
`BasedOn`) when a site legitimately differs — never fork the recipe.

| Style | Base | Recipe | Notes |
|---|---|---|---|
| `SubtleCard` | `Border` | `SubtleBg`/`SubtleBorder`, radius card | inner card inside a panel; semantic variants keep the base and override `BorderBrush` (Info/Warning in Mode/Plugin) |
| `PanelCard` | `Border` | `CardBg`/`CardBorderStrong`, radius card | raised container: rails, filter panels, status/detail cards |
| `TileCard` | `Border` | `CardBg`/`CardBorder`, radius pill | soft tile surfaces (Home tiles, option cards); strong-edge sites override `BorderBrush` |
| `ModalCard` | `Border` | `FlyoutBg`/`WhiteTint33`, radius panel, centered | centered dialog card (confirm, launch options, mode picker, onboarding — the last overrides `RadiusModal`) |
| `MediaSlot` | `Border` | `MediaSlotBrush` + `ClipToBounds` | grey surface a cover image paints onto; height/width/corner vary per context (tile strip, mini thumb, flyout cover) |
| `ScrimLayer` | `Grid` | `ScrimBrush` stretched over the page (margin = −`PageMargin`) | detail-flyout overlay layer; host adds row spans + dismiss `<Border>` |
| `FlyoutPanel` | `Border` | `FlyoutBg`/`WhiteTint22`, left edge border, docked right | detail-flyout panel; width/DataContext/focus stay local (Manage/Fixes use fixed widths) |
| `RowButton` | `Button` | transparent, hover `HoverBg`, `RadiusChip`, disabled 0.5 | clickable list row; local `RowButtonStyle` (Builds) adds its own padding/margin — intentional, keep it |
| `PageSearchBox` | `ui:TextBox` | clear button + search glyph | every page/list search field; specialized fields override margins/visibility |
| `Chip` | `Border` | `ChipBg`, `RadiusBadge`, `5,1` pad | small tag chip `#2a2440`; MOD-003 uses an inline chip template with an off-state trigger |
| `MetaText` | `TextBlock` | `FontCaption` + `MutedTextBrush` (`BasedOn CaptionText`) | smallest muted tier: depot ids, authors, state labels |
| `CaptionText` | `TextBlock` | `FontSmall` + `MutedTextBrush` | secondary text: timestamps, meta lines, filter labels (~80 sites) |
| `MutedBodyText` | `TextBlock` | `FontBody` + `MutedTextBrush` (`BasedOn BodyText`) | de-emphasized body: setting hints, status descriptions (~58 sites) |
| `BodyText` | `TextBlock` | `FontBody` + `BodyTextBrush` | explicit body text where a site pins it (row labels, status lines). NOTE: `FontBody` alone is NOT this — implicit fg is brighter; don't migrate bare `FontBody` sites |
| `SubtitleText` | `TextBlock` | `FontEmphasis` + `MutedTextBrush` (`BasedOn MutedBodyText`) | page/dialog subtitle (`PageHeader`, `EmptyState`, onboarding) |
| `ValueText` | `TextBlock` | `FontBody` + `HeadingTextBrush` | bright right-hand text of a label:value row |
| `EmphasisText` | `TextBlock` | `FontEmphasis` + `SemiBold` | base for emphasized labels; semantic-color sites compose with their `Foreground` (diff counters, toggle headers). `SectionHeader`/`ContentHeader` derive from it |
| `FieldLabel` | `TextBlock` | `FontEmphasis` + `Medium` | label over a form input (Settings rows) |
| `RowTitle` | `TextBlock` | `FontBody` + `SemiBold` | list-row name / compact group label |
| `CardTitle` | `TextBlock` | `FontSection` + `SemiBold` | card or group heading |
| `DialogTitle` | `TextBlock` | `FontTitle` + `SemiBold` | modal/flyout title |
| `ConfirmTitle` | `TextBlock` | `FontTitle` + `Bold` | confirm-dialog title — heavier than `DialogTitle` on purpose |
| `DetailTitle` | `TextBlock` | `FontHeading` + `Bold` | hero name on a detail surface (flyout game name) |
| `WarningText`/`SuccessText`/`DangerText` | `TextBlock` | `FontBody` + semantic brush (`BasedOn BodyText`) | status-colored message at the canonical size |
| `RailEmptyHint` | `TextBlock` | `BasedOn CaptionText` + `4,16,4,0` margin + wrap | small caption inside a narrow list rail when the filtered list is empty — NOT a page-level `EmptyState` |
| `FormPageColumn` | `StackPanel` | `MaxWidth=760`, left-anchored, `PageScrollMargin` | form-style page column; override `Margin` for non-scrolling layouts (Mode) |
| `DropdownSurface` | `Border` (`AddView` local) | `FlyoutBg`/`CardBorder`, radius pill | autocomplete/no-results dropdown under the search box |
| `DiffRowTemplate` | `DataTemplate` | diff row → SteamDB: title + meta + DLC/SHARED badges | shared by `AddView` and `ConfirmOverlay`; command binds through the host `UserControl` DataContext |

## Layout recipes (per-view resources, copy consciously)

| Recipe | Where | Notes |
|---|---|---|
| `RowButtonStyle` | `BuildsView` | `BasedOn=RowButton` + per-list padding/margins — the deltas are **intentional**, don't merge them |
| `CardTileButton` | `HomeView` | clickable tile: `TileCard` chrome + hover brighten (`WhiteTint18`/`WhiteTint33`) |
| Flyout | `ManageView`, `FixesView` | `ScrimLayer` + `FlyoutPanel` + inner `Grid Margin="{StaticResource PanelContentPadding}"`; `DismissOnEscape` + `DismissOnClick` dismiss, `ElementName=Root`/`AncestorType` to reach the page VM |

## Virtualization

`VirtualizingWrapPanel` powers the Manage/Fixes grids (adaptative card count +
UI virtualization). Plain `ItemsControl` stacks are fine under ~100 rows;
Downloads history is capped with a "show more" pager instead.

## Shared controls (`Views/` — TECH-001)

| Control | Purpose |
|---|---|
| `EmptyState` | icon + title + optional subtitle + optional action; the no-selection/empty-listing recipe |
| `StatusBadge` | read-only status chip: `Tone` (Neutral/Accent/Success/Warning/Amber/Caution/Secondary) supplies the bg/border/fg triple; `Color`/`Fill`/`BorderBrush` (Brush or hex) override; `Glyph`, `InnerPadding`, `Large`, `Mono` |
| `ChipButton` | clickable filter chip: `Command`/`CommandParameter` + `IsActive` rendered per `ActiveKind` (`AccentText` muted→accent, `Filled` tint→solid, `AccentOrStrike` accent→struck muted) |
| `BusyProgress` | `Maximum=100` bar whose visibility follows `Busy`; determinate/indeterminate via DPs |
| `BusyHint` | indeterminate ring + muted operation hint; `Orientation=Vertical` centers for full-panel loading |
| `PagerBar` | the one pager: compact ‹ "Página x de y" › + per-page below (default) or `Numbered` (‹ 1 2 … 28 › + per-page right); binds the `PagedListViewModel` DataContext directly; `ShowNav` hides nav while keeping per-page |
| `DropZone` | drag-target card for .lua drops |
| `FeaturedStrip` | titled card strip: `ContentHeader` + ‹/› chevrons + horizontal `ScrollViewer`; `Title`, `ItemsSource`, `ItemTemplate` DPs; owns wheel→horizontal translation and per-card scroll snap (190+10 stride) |
| `ConfirmOverlay` | in-page confirmation overlay |

For a *two-way* filter chip (no Command — `IsChecked` drives the VM directly) use
`{StaticResource ChipFilledToggle}` on a `ToggleButton` — same filled look as
`ChipButton ActiveKind="Filled"`. Never put `Command` and `IsChecked` TwoWay on
the same VM property (double flip).

**TECH-001 decision — one library, same assembly.** These six controls plus the
converters/behaviors/tokens ARE the component library, kept in
`LuaTools.Presentation.Views` inside the single WPF assembly rather than a
separate `LuaTools.Controls` project. A second assembly buys nothing today:
there is exactly one visual host (the CLI renders no XAML), the controls reuse
app resources (`*Brush` tokens), and a separate project would add load/DI friction.
Revisit only if a second visual host ever appears.

**RES-002 decision — overlay flyout IS the responsive pattern.** Detail views are
scrim+right-panel flyouts (Manage, Fixes): on narrow windows they cover the
list and scrim-click/Escape/✕ act as "back"; on wide windows they read as a
detail side-panel. A literal master→detail layout swap was rejected — it doubles
layout maintenance for no UX gain over the overlay, which already adapts.

## Standard controls

- Search: `ui:TextBox` with `Icon=Search24`, `ClearButtonEnabled=True`,
  `UpdateSourceTrigger=PropertyChanged` + debounced `*DebouncedAsync` in the VM
  (`DebounceGate` owns the cancel-previous+last-wins idiom — never hand-roll a
  `_searchCts` field again).
- Detail flyouts: see recipe table — never a modal dialog.
- Confirmations: `MessageBox` with the item count in the question.
- Status text: `TextBlock` + `StatusToBrush`/`DownloadStatusVisual`, never raw hex.
- Pagers: `PagerBar`, bound straight onto `PagedListViewModel<T>`.
- Chips: `StatusBadge` (read-only) / `ChipButton` (command) / `ChipFilledToggle`
  (two-way toggle). The pill Border recipe is banned inline.

## State matrix (UI-0002)

Every listing page covers the same four states — the check before shipping a new
one. `P = populated`, `L = loading`, `E = empty`, `F = failed`.

| View | L | E | F | P extras |
|---|---|---|---|---|
| Manage | `BusyHint` + `LoadingPhase` + 15 s stall note | `EmptyState` (`EmptyMessage`) | same `EmptyState` + retry (`EmptyActionText`→`RetryLoadCommand`) | pending-details hint, skeleton N/A (scan is local+fast) |
| Builds | `BusyHint` depots | `EmptyState` + action → Manage | `EmptyMessage` | windowed pages N/A (compact pager — picker) |
| Fixes | skeleton cards (`PAT-004`) + `BusyHint` | `EmptyMessage` | `EmptyMessage` | tag chips cap 3 rows (PAT-002) |
| Downloads | row `BusyProgress` | `EmptyMessage` | per-row retry action | failure-code chip (LT-DIAG-002) |
| Add | `BusyHint` search | `EmptyMessage` | `EmptyMessage` + `Add_Retry` | detail flyout inline |
| Settings/Plugin/Home/Mode | `BusyHint`/`BusyProgress` | `EmptyState`/inline | toast/`EmptyMessage` | — |

A failed load MUST offer a retry path (action button or explicit message) — a bare
"couldn't load" with no way back is a bug (verified: Manage, Add, Downloads).

## Consolidation decisions (UI-2102)

- **PagerBar over three markup copies.** Manage needed windowed page numbers in a
  fixed 320px zone (rapid-click stability) + per-page overlaid right; Builds
  needed compact label + per-page below. One control, `Numbered` toggles the
  variant, `ShowNav` preserves Manage's "nav hides under 2 pages, per-page stays".
- **ChipButton over six pill templates.** The Button/ControlTemplate pill was
  re-declared per site with a bespoke "active" DataTrigger. Three recorded looks
  (`AccentText`, `Filled`, `AccentOrStrike`) cover every site; a fourth look is a
  reason to extend the enum, not to paste a new template. Two-way `IsChecked`
  chips stay `ToggleButton` + `ChipFilledToggle` (MyGames) — binding `Command`
  and `IsChecked` TwoWay to one property double-fires the toggle.
- **StatusBadge tones over per-site tint pairs.** The chip's bg/border/fg brush
  triple was hand-picked ~15×. `Tone` names the semantic triple; `Color`/`Fill`/
  `BorderBrush` still accept VM brushes/hex for status-bound badges.
- **FilterOptionTemplate in App.xaml** (was ×3): one DataTemplate converts the
  English VM key → localized label for every filter/page-size ComboBox.
- **DebounceGate** owns the `_cts?.Cancel(); _cts = new()` + stale-write guard
  idiom (was duplicated across search/detail VMs).

## New view / control checklist (UI-2103)

1. States: all four rows of the matrix covered (`L`/`E`/`F`/`P`); failure → retry.
2. Tokens only — no literal `FontSize`/`CornerRadius`/hex outside App.xaml
   (`scripts/check-ui-debt.py` gates this).
3. Text: every visible string via `res:Strings.*` (`check-i18n.py`); hardcoded
   Latin-alphabet `Text`/`Content`/`ToolTip` fails the gate.
4. A11y: `AutomationProperties.Name` on icon-only buttons/images/inputs;
   `LiveSetting="Polite"` on state announcements (`check-a11y.py`); contrast via
   `check-contrast.py`.
5. Shared controls before local markup: `EmptyState`, `BusyHint`, `BusyProgress`,
   `StatusBadge`, `ChipButton`, `PagerBar`, `DropZone`, `ConfirmOverlay`.
6. Batch selection: `NotifySelectionChanged()` after the loop, not per item.
7. Debounce: `DebounceGate` for search/details loads; check `Owns()` before
   writing view state.
