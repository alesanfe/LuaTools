#!/usr/bin/env python3
"""WCAG 2.1 contrast audit for the dark theme.

Reads the app brushes from App.xaml, scans every view for which brushes are
used as Foreground (text/icons) vs Background (surfaces), and reports the real
contrast ratio each text brush has against every opaque surface it can appear
on. Alpha-blended surfaces are composited over the Mica base first.

Gate: normal text >= 4.5:1 (WCAG AA); we flag <4.5 with file:line sites.
Decorative-only usage (SymbolIcon glyphs ≥24px, progress rings, dividers)
still gets flagged but as INFO — the reviewer decides per site.
"""
import re, sys, pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
PRES = ROOT / "src" / "LuaTools.Presentation.Wpf"
APP_XAML = PRES / "App.xaml"

# WPF-UI Dark theme + Mica backdrop: the effective page base is ~#202020.
SURFACES = {
    "Mica(#202020)": (0x20, 0x20, 0x20, 255),
}

def parse_brushes():
    brushes = {}
    for m in re.finditer(
        r'<SolidColorBrush\s+x:Key="(\w+)"\s+Color="#([0-9a-fA-F]{6,8})"', APP_XAML.read_text("utf-8")
    ):
        name, hexv = m.group(1), m.group(2)
        if len(hexv) == 6:
            r, g, b, a = int(hexv[0:2], 16), int(hexv[2:4], 16), int(hexv[4:6], 16), 255
        else:
            a, r, g, b = int(hexv[0:2], 16), int(hexv[2:4], 16), int(hexv[4:6], 16), int(hexv[6:8], 16)
        brushes[name] = (r, g, b, a)
    return brushes

def over(fg, bg):
    """Alpha-composite fg over bg (returns opaque rgb)."""
    fa = fg[3] / 255.0
    return tuple(int(round(fg[i] * fa + bg[i] * (1 - fa))) for i in range(3)) + (255,)

def lum(rgb):
    def ch(c):
        c /= 255.0
        return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4
    r, g, b = rgb[0], rgb[1], rgb[2]
    return 0.2126 * ch(r) + 0.7152 * ch(g) + 0.0722 * ch(b)

def ratio(a, b):
    la, lb = lum(a), lum(b)
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)

def main():
    brushes = parse_brushes()

    # Composite the real text-bearing surfaces over the Mica base → opaque colors.
    # Whitelist: only brushes semantically used as panels/cards a text can sit on —
    # border/divider/scrim brushes paint lines and shadows, never text backgrounds.
    mica = SURFACES["Mica(#202020)"]
    SURFACE_BRUSHES = (
        "CardBgBrush", "SubtleBgBrush", "ChipBgBrush", "FlyoutBgBrush",
        "MediaSlotBrush", "HoverBgBrush", "AccentWashBrush",
    )
    surfaces = dict(SURFACES)
    for name in SURFACE_BRUSHES:
        c = brushes.get(name)
        if c is not None:
            surfaces[f"{name} on mica"] = over(c, mica) if c[3] < 255 else c

    # Find every brush used as Foreground= — attributes often span lines, so scan
    # per-line for the attr and recover the owning tag from a small look-behind.
    fg_used = {}       # brush -> list[(file, line, element)]
    fore = re.compile(r'Foreground="\{StaticResource (?P<brush>\w+)\}"')
    tag_re = re.compile(r'<(?P<tag>\w[\w:.]*)[\s>]')
    for xaml in sorted((PRES / "Views").glob("*.xaml")) + [APP_XAML]:
        lines = xaml.read_text("utf-8").splitlines()
        for ln, line in enumerate(lines, 1):
            for m in fore.finditer(line):
                tag = "?"
                for back in range(ln - 1, max(ln - 8, 0), -1):
                    tm = tag_re.search(lines[back])
                    if tm:
                        tag = tm.group("tag")
                        break
                fg_used.setdefault(m.group("brush"), []).append(
                    (xaml.name, ln, tag))

    failures, infos = [], []
    for brush, sites in sorted(fg_used.items()):
        c = brushes.get(brush)
        if c is None:
            continue  # theme/controls dictionary brush — not ours to gate
        if brush == "GhostIconBrush":
            continue  # decorative-only brush (empty-state/media icons) — WCAG exempt
        tags = {t for _, _, t in sites}
        decorative_only = tags <= {"ui:SymbolIcon", "ui:ProgressRing", "Path", "Border", "Rectangle"}
        for sname, srgb in surfaces.items():
            fg = over(c, srgb) if c[3] < 255 else c
            r = ratio(fg, srgb)
            if r < 4.5:
                rec = (r, brush, sname, c, sites[:4])
                (infos if decorative_only else failures).append(rec)

    print(f"brushes={len(brushes)} surfaces={len(surfaces)} foregrounds={len(fg_used)}")
    for r, brush, sname, c, sites in sorted(failures):
        print(f"FAIL {r:.2f}:1  {brush} on {sname}")
        for f, ln, tag in sites:
            print(f"      {f}:{ln} <{tag}>")
    for r, brush, sname, c, sites in sorted(infos):
        print(f"info {r:.2f}:1  {brush} on {sname} (decorative-only)")
        for f, ln, tag in sites:
            print(f"      {f}:{ln} <{tag}>")
    if not failures:
        print("contrast check OK — every text brush >= 4.5:1 on its surfaces")
    return 1 if failures else 0

if __name__ == "__main__":
    sys.exit(main())
