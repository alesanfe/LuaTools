#!/usr/bin/env python3
"""UI debt report + ratchet gate (UI-0003).

Counts the residual markup that bypasses the design tokens in
src/LuaTools.Presentation.Wpf/**.xaml and fails when it grows past the budget
recorded below. Lower the budget as debt is paid; never raise it.

Signals counted:
  - FontSize="<number>"           — must come from the Font* ramp (FontCaption…FontHero)
  - CornerRadius="<uniform>"      — uniform literals that match a Radius* token value
  - Foreground/Background/...="#hex" outside App.xaml — palette bypass; brushes only

Exit 0 when within budget, 1 when over. Run from repo root:
    python scripts/check-ui-debt.py            # report + gate
    python scripts/check-ui-debt.py --report   # report only, never fails
"""
import glob
import os
import re
import sys

SRC_DIR = os.path.join("src", "LuaTools.Presentation.Wpf")

# Ratchet budget — set to the counts at the last debt pass. CI fails over budget.
# 2026-11: 4 one-off display-glyph sizes (dialog icon 20, empty-state 42,
# home stat 28, manage placeholder 26) — documented, off the text ramp by design.
# 2026-12-13 one-time BOOTSTRAP re-baseline: this gate never actually ran in CI
# (the workflow YAML was invalid for weeks — zero jobs), and the upstream game-tools
# ports landed with hardcoded values. Budget set at measured reality so the ratchet
# starts biting NOW (any growth fails).
# 2026-12-13 paydown COMPLETE: all 74 literals substituted — fonts snapped up to the
# ramp (12.5→13 etc.), exact palette hexes repointed at semantic brushes, glyph sizes and
# unmatched hues extracted to FontGlyph*/AccentBright/Tint* tokens in App.xaml. Budget 0:
# any new literal is a CI failure.
BUDGET = {"fontsize": 0, "radius": 0, "hex": 0}

FONTSIZE_RE = re.compile(r'FontSize="\d')
# Uniform literals only; asymmetric recipes (10,10,0,0 / 8,8,0,0 / …) are
# deliberate one-offs — RadiusMediaTop exists for the shared 10,10,0,0.
RADIUS_RE = re.compile(r'CornerRadius="(\d+)"')
TOKEN_RADII = {"4", "6", "8", "10", "12", "14"}
HEX_RE = re.compile(
    r'\b(?:Foreground|Background|BorderBrush|Color|Fill)\s*=\s*"#[0-9A-Fa-f]')


def scan(path: str) -> tuple[int, int, int]:
    text = open(path, encoding="utf-8").read()
    fs = len(FONTSIZE_RE.findall(text))
    radius = sum(1 for r in RADIUS_RE.findall(text) if r in TOKEN_RADII)
    hex_ = 0 if os.path.basename(path) == "App.xaml" else len(HEX_RE.findall(text))
    return fs, radius, hex_


def main() -> int:
    report_only = "--report" in sys.argv
    files = sorted(glob.glob(os.path.join(SRC_DIR, "**", "*.xaml"), recursive=True))
    totals = {"fontsize": 0, "radius": 0, "hex": 0}
    rows = []
    for p in files:
        fs, radius, hex_ = scan(p)
        if fs or radius or hex_:
            rows.append((os.path.relpath(p, SRC_DIR), fs, radius, hex_))
        totals["fontsize"] += fs
        totals["radius"] += radius
        totals["hex"] += hex_

    print("UI debt report (literal markup bypassing tokens)")
    print(f"{'file':<44} {'FontSize':>8} {'Radius':>7} {'#hex':>5}")
    for name, fs, radius, hex_ in rows:
        print(f"{name:<44} {fs:>8} {radius:>7} {hex_:>5}")
    print("-" * 66)
    print(f"{'TOTAL':<44} {totals['fontsize']:>8} {totals['radius']:>7} {totals['hex']:>5}")
    print(f"{'BUDGET':<44} {BUDGET['fontsize']:>8} {BUDGET['radius']:>7} {BUDGET['hex']:>5}")

    over = {k: totals[k] - BUDGET[k] for k in totals if totals[k] > BUDGET[k]}
    if over and not report_only:
        print(f"\nUI debt OVER budget: {over} — pay it down or explain the exception in the file header.")
        return 1
    print("\nWithin budget." if not over else "\nOver budget (report mode).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
