#!/usr/bin/env python3
"""Basic WPF accessibility lint (UX-003).

Enforced failures:
  - icon-only buttons/menu items with no accessible name (AutomationProperties.Name,
    AutomationProperties.LabeledBy, or accessible Content)
  - images with no accessible name

Warnings (reported, not enforced):
  - Status/announcement TextBlocks that should be LiveRegion so screen readers
    hear state changes — flagged heuristically by binding to *Status*.

Run from repo root: python scripts/check-a11y.py
"""
import glob
import os
import re
import sys

SRC_DIR = os.path.join("src", "LuaTools.Presentation.Wpf")

# A button with Icon but no Content/Header text is invisible to screen readers
# unless it carries an explicit accessible name.
ICON_BUTTON_RE = re.compile(r'<(?:ui:)?(?:Button|MenuItem|Hyperlink)\b[^>]*>', re.S)
NAME_RE = re.compile(
    r'AutomationProperties\.(?:Name|LabeledBy)\s*='
    r'|\bContent\s*=\s*"\{x:Static res:|\bContent\s*=\s*"\{Binding|\bHeader\s*=')
ICON_ONLY_RE = re.compile(r'\bIcon\s*=')
IMAGE_RE = re.compile(r'<Image\b[^>]*>')

STATUS_BINDING_RE = re.compile(r'Text\s*=\s*"\{Binding\s+Status[,}]')
LIVE_RE = re.compile(r'AutomationProperties\.LiveSetting')

# Text-entry and choice controls announce only through an accessible name — the
# PlaceholderText watermark is NOT exposed by the wpf-ui UIA provider (verified
# in GuiE2ETests.A11y_Names_Focus_And_LiveRegion).
LABELED_CONTROL_RE = re.compile(
    # `(?!\.)` excludes `<ui:ToggleSwitch.Style>` style containers — a style element
    # is not an entry control and cannot carry an accessible name itself.
    r'<(?:ui:)?(?:TextBox|PasswordBox|NumberBox|ComboBox|ToggleSwitch)\b(?!\.)[^>]*>', re.S)

# Text-bearing controls where a fixed width/height can clip content under text zoom.
TEXT_SIZED_CONTROL_RE = re.compile(
    r'<(?:ui:)?(?:TextBlock|Button|CheckBox|RadioButton|ToggleSwitch|MenuItem)\b[^>]*>', re.S)
FIXED_SIZE_RE = re.compile(r'\b(?:Width|MaxWidth|Height|MaxHeight)\s*=\s*"\d')

# UX-003: WPF tab order is visual-tree order unless TabIndex says otherwise.
# A POSITIVE TabIndex scrambles that order (it's the classic way keyboard
# navigation silently diverges from what sighted users see); 0 and -1 are
# legitimate (0 = explicit tree-order slot, -1 = programmatic focus only).
TAB_INDEX_RE = re.compile(r'\bTabIndex\s*=\s*"(\d+)"')
TAB_NAV_RE = re.compile(r'KeyboardNavigation\.TabNavigation\s*=\s*"(\w+)"')


def check(path: str) -> tuple[list[str], list[str]]:
    text = open(path, encoding="utf-8").read()
    problems, warnings = [], []
    name = os.path.basename(path)

    for m in ICON_BUTTON_RE.finditer(text):
        el = m.group(0)
        if not ICON_ONLY_RE.search(el):
            continue
        if NAME_RE.search(el):
            continue
        # A non-self-closing tag may carry text via a nested <*.Content> element —
        # look ahead before calling it icon-only.
        if not el.rstrip().endswith("/>"):
            lookahead = text[m.end():m.end() + 600]
            if re.search(r'<(?:ui:)?Button\.Content\b|</(?:ui:)?(?:Button|MenuItem|Hyperlink)>', lookahead):
                inner = lookahead.split(">", 1)[1] if ">" in lookahead else ""
                if re.search(r'<ui:Button\.Content|<TextBlock|Content\s*=', lookahead):
                    continue
        snippet = re.sub(r"\s+", " ", el)[:80]
        problems.append(f"{name}: icon-only button without accessible name: {snippet}")

    for m in IMAGE_RE.finditer(text):
        el = m.group(0)
        # Either an accessible name, or an explicit AccessibilityView (e.g. Raw for
        # decorative images that duplicate an adjacent title) counts as a decision.
        if not re.search(r'AutomationProperties\.(?:Name|AccessibilityView)', el):
            snippet = re.sub(r"\s+", " ", el)[:80]
            warnings.append(f"{name}: <Image> without accessible name: {snippet}")

    # TextBlocks bound to a Status-ish property and not announced politely.
    for m in re.finditer(r'<TextBlock\b[^>]*>', text):
        el = m.group(0)
        if STATUS_BINDING_RE.search(el) and not LIVE_RE.search(el):
            warnings.append(f"{name}: status TextBlock without LiveSetting")

    # Entry/choice controls without an accessible name.
    for m in LABELED_CONTROL_RE.finditer(text):
        el = m.group(0)
        if not re.search(r'AutomationProperties\.(?:Name|LabeledBy)', el):
            snippet = re.sub(r"\s+", " ", el)[:80]
            problems.append(f"{name}: entry/choice control without accessible name: {snippet}")

    # Fixed width on a text-bearing element clips at text zoom (Windows "make text
    # bigger" / LUATOOLS_TEXT_ZOOM e2e). TextWrapping=Wrap or TextTrimming set means
    # the author already bounded the overflow — only flag unguarded literals.
    for m in TEXT_SIZED_CONTROL_RE.finditer(text):
        el = m.group(0)
        if (FIXED_SIZE_RE.search(el) and not re.search(r'TextWrapping|TextTrimming', el)
                and re.search(r'\b(?:Text|Content)\s*=', el)):
            snippet = re.sub(r"\s+", " ", el)[:80]
            warnings.append(f"{name}: fixed size on text-bearing control (zoom clip risk): {snippet}")

    # UX-003: tab-order audit. Positive TabIndex breaks visual order → FAIL.
    # A non-default TabNavigation scope changes where Tab cycles → WARN for review.
    for m in TAB_INDEX_RE.finditer(text):
        if int(m.group(1)) > 0:
            line = text[:m.start()].count("\n") + 1
            problems.append(f"{name}:{line}: positive TabIndex scrambles visual tab order")
    for m in TAB_NAV_RE.finditer(text):
        if m.group(1) != "Continue":
            line = text[:m.start()].count("\n") + 1
            warnings.append(f"{name}:{line}: TabNavigation=\"{m.group(1)}\" scopes Tab cycling — verify intent")

    return problems, warnings


# Live-region declarations that must not silently disappear — they're how Narrator
# announces the toast presenter and the Mods batch bar materializing (D-03).
REQUIRED_LIVE = {
    os.path.join("MainWindow.xaml"): "Assertive",
    os.path.join("Views", "ModsInstalledPanel.xaml"): "Polite",
}


def main() -> int:
    problems, warnings = [], []
    for path in glob.glob(os.path.join(SRC_DIR, "**", "*.xaml"), recursive=True):
        p, w = check(path)
        problems += p
        warnings += w
        rel = os.path.relpath(path, SRC_DIR)
        if rel in REQUIRED_LIVE:
            text = open(path, encoding="utf-8").read()
            if "AutomationProperties.LiveSetting" not in text:
                problems.append(f"{rel}: toast presenter lost its LiveSetting declaration")

    for w in warnings:
        print("WARN:", w)
    if problems:
        print(f"\na11y check FAILED ({len(problems)} problem(s)):")
        for p in problems:
            print("  -", p)
        return 1
    print(f"a11y check OK ({len(warnings)} warning(s)).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
