#!/usr/bin/env python3
"""WCAG 2.1 contrast audit for dark AND light themes (UX-THEME-002).

Reads the app brushes from App.xaml. Brush colors are either literal hex or
{DynamicResource LuaThemeX} — the latter resolve through the Dark/Light blocks of
Theme/LuaThemePalette.cs (compiled code — BAML-deferred XAML palettes deliver raw
strings to freezable contexts, which rendered brushes transparent).
Each theme's text brushes are audited against that theme's surfaces: alpha-blended
surfaces are composited over the theme's Mica base first.

Gate: normal text >= 4.5:1 (WCAG AA); we flag <4.5 with file:line sites.
Decorative-only usage (SymbolIcon glyphs >=24px, progress rings, dividers)
still gets flagged but as INFO — the reviewer decides per site.
"""
import re, sys, pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
PRES = ROOT / "src" / "LuaTools.Presentation.Wpf"
APP_XAML = PRES / "App.xaml"
THEME_DIR = PRES / "Theme"

# WPF-UI theme + Mica backdrop effective page bases (from the vendor theme
# dictionaries: SolidBackgroundFillColorBase dark=#202020, light=#F3F3F3).
PALETTE_CS = THEME_DIR / "LuaThemePalette.cs"
THEMES = {
    "dark":  {"mica": (0x20, 0x20, 0x20, 255), "palette": "Dark"},
    "light": {"mica": (0xF3, 0xF3, 0xF3, 255), "palette": "Light"},
}

# Vendor theme colors referenced via DynamicResource (not LuaTheme*). Values
# lifted from Wpf.Ui Resources/Theme/{Dark,Light}.xaml.
VENDOR_DYN = {
    "AccentFillColorDisabled": {
        "dark":  (0xFF, 0xFF, 0xFF, 0x28),
        "light": (0x00, 0x00, 0x00, 0x37),
    },
}

def parse_hex(hexv):
    if len(hexv) == 6:
        return (int(hexv[0:2], 16), int(hexv[2:4], 16), int(hexv[4:6], 16), 255)
    return (int(hexv[2:4], 16), int(hexv[4:6], 16), int(hexv[6:8], 16), int(hexv[0:2], 16))

def parse_color_dict(palette):
    """[K] = Color.FromArgb(0xAA,0xRR,0xGG,0xBB) inside the named block -> {K: (r,g,b,a)}"""
    out = {}
    src = PALETTE_CS.read_text("utf-8") if PALETTE_CS.exists() else ""
    block = re.search(palette + r'\s*\{\s*get;\s*\}\s*=.*?\{(?P<body>.*?)\};', src, re.S)
    for m in re.finditer(
        r'\["(\w+)"\]\s*=\s*Color\.FromArgb\(0x([0-9a-fA-F]{2}),\s*0x([0-9a-fA-F]{2}),\s*0x([0-9a-fA-F]{2}),\s*0x([0-9a-fA-F]{2})\)',
        block.group("body") if block else "",
    ):
        a, r, g, b = (int(m.group(i), 16) for i in range(2, 6))
        out[m.group(1)] = (r, g, b, a)
    return out

def parse_brushes():
    """name -> ("hex", rgba) | ("dyn", key). DynamicResource keys resolve per theme."""
    brushes = {}
    for m in re.finditer(
        r'<SolidColorBrush\s+x:Key="(\w+)"[^>]*?Color="(?:#([0-9a-fA-F]{6,8})|\{DynamicResource (\w+)\})"',
        APP_XAML.read_text("utf-8"),
    ):
        name, hexv, dyn = m.group(1), m.group(2), m.group(3)
        brushes[name] = ("hex", parse_hex(hexv)) if hexv else ("dyn", dyn)
    return brushes

def resolve(entry, theme, color_tables):
    kind, val = entry
    if kind == "hex":
        return val
    if val in VENDOR_DYN:
        return VENDOR_DYN[val].get(theme)
    return color_tables[theme].get(val)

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
    color_tables = {t: parse_color_dict(cfg["palette"]) for t, cfg in THEMES.items()}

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

    all_failures, all_infos = [], []
    for theme, cfg in THEMES.items():
        mica = cfg["mica"]
        # Composite the real text-bearing surfaces over the theme's Mica base.
        # Whitelist: only brushes semantically used as panels/cards a text can
        # sit on — border/divider/scrim brushes paint lines, never text bgs.
        SURFACE_BRUSHES = (
            "CardBgBrush", "SubtleBgBrush", "ChipBgBrush", "FlyoutBgBrush",
            "MediaSlotBrush", "HoverBgBrush", "AccentWashBrush",
            "PanelBgBrush", "OverlayCardBgBrush",
        )
        surfaces = {f"Mica({mica[0]:02X}{mica[1]:02X}{mica[2]:02X})": mica}
        for name in SURFACE_BRUSHES:
            entry = brushes.get(name)
            c = resolve(entry, theme, color_tables) if entry else None
            if c is not None:
                surfaces[f"{name} on mica"] = over(c, mica) if c[3] < 255 else c

        # The one verified text-on-semantic-card pairing: StatusBadge puts
        # MintText on SuccessCardMutedBg (BuildsView). Other semantic cards back
        # icon-only buttons — non-text (3:1), not gated here.
        EXTRA_PAIRS = {
            "MintTextBrush": ("SuccessCardMutedBgBrush",),
        }
        pair_surfaces = {}
        for fg_brush, bg_names in EXTRA_PAIRS.items():
            for bg in bg_names:
                entry = brushes.get(bg)
                c = resolve(entry, theme, color_tables) if entry else None
                if c is not None:
                    pair_surfaces[(fg_brush, bg)] = over(c, mica) if c[3] < 255 else c

        failures, infos = [], []
        for brush, sites in sorted(fg_used.items()):
            entry = brushes.get(brush)
            c = resolve(entry, theme, color_tables) if entry else None
            if c is None:
                continue  # theme/controls dictionary brush — not ours to gate
            if brush == "GhostIconBrush":
                continue  # decorative-only brush (empty-state/media icons) — WCAG exempt
            tags = {t for _, _, t in sites}
            decorative_only = tags <= {"ui:SymbolIcon", "ui:ProgressRing", "Path", "Border", "Rectangle"}
            brush_surfaces = dict(surfaces)
            for (fb, bg), srgb in pair_surfaces.items():
                if fb == brush:
                    brush_surfaces[f"{bg} (paired)"] = srgb
            for sname, srgb in brush_surfaces.items():
                fg = over(c, srgb) if c[3] < 255 else c
                r = ratio(fg, srgb)
                if r < 4.5:
                    rec = (r, brush, sname, sites[:4])
                    (infos if decorative_only else failures).append(rec)

        all_failures += [(theme,) + rec for rec in failures]
        all_infos += [(theme,) + rec for rec in infos]
        print(f"[{theme}] brushes={len(brushes)} surfaces={len(surfaces)} foregrounds={len(fg_used)}")

    for theme, r, brush, sname, sites in sorted(all_failures):
        print(f"FAIL [{theme}] {r:.2f}:1  {brush} on {sname}")
        for f, ln, tag in sites:
            print(f"      {f}:{ln} <{tag}>")
    for theme, r, brush, sname, sites in sorted(all_infos):
        print(f"info [{theme}] {r:.2f}:1  {brush} on {sname} (decorative-only)")
        for f, ln, tag in sites:
            print(f"      {f}:{ln} <{tag}>")
    if not all_failures:
        print("contrast check OK — every text brush >= 4.5:1 on its surfaces (both themes)")
    return 1 if all_failures else 0

if __name__ == "__main__":
    sys.exit(main())
