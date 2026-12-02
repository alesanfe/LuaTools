# Strip stale namespace qualifiers from references to types that moved to
# LuaTools.Domain / LuaTools.Application. Global usings resolve the bare names.
import re
from pathlib import Path

ROOT = Path(r"C:\Users\alex0\PycharmProjects\LuaTools")

# type -> new namespace, scraped from the moved sources
TYPEMAP = {}
for f in list((ROOT / "src/LuaTools.Domain").rglob("*.cs")) + list((ROOT / "src/LuaTools.Application").rglob("*.cs")):
    m = re.search(r"^namespace ([\w.]+)", f.read_text(encoding="utf-8"), re.M)
    if m is None:
        continue
    ns = m.group(1)
    for m in re.finditer(r"public\s+(?:sealed\s+|abstract\s+|static\s+|partial\s+)*(?:class|record|interface|enum|struct)\s+(\w+)", f.read_text(encoding="utf-8")):
        TYPEMAP[m.group(1)] = ns

def set_for(ns):
    return {t for t, n in TYPEMAP.items() if n == ns}

DL = set_for("LuaTools.Domain.Downloads")
MODS = set_for("LuaTools.Domain.Mods") | {"IGameModInstaller"}
ROOTT = set_for("LuaTools.Domain")
ABS = set_for("LuaTools.Application.Abstractions")

def alt(names):
    return "(?:" + "|".join(sorted((re.escape(n) for n in names), key=len, reverse=True)) + ")"

PATTERNS = [
    # Services.Downloads.X / Downloads.X where X moved
    (re.compile(r"(?<![\w.])(?:LuaToolsGui\.Services\.|Services\.)?Downloads\.(" + alt(DL) + r")\b"), r"\1"),
    (re.compile(r"(?<![\w.])(?:LuaToolsGui\.Services\.|Services\.)?Mods\.(" + alt(MODS) + r")\b"), r"\1"),
    (re.compile(r"(?<![\w.])(?:LuaToolsGui\.Services\.|Services\.)?Abstractions\.(" + alt(ABS) + r")\b"), r"\1"),
    (re.compile(r"(?<![\w.])(?:LuaToolsGui\.)?Models\.(" + alt(ROOTT) + r")\b"), r"\1"),
]

changed = []
targets = list((ROOT / "src/LuaToolsGui").rglob("*.cs")) + list((ROOT / "tests").rglob("*.cs"))
for f in targets:
    if "obj" in f.parts or "bin" in f.parts:
        continue
    s = f.read_text(encoding="utf-8")
    orig = s
    for pat, rep in PATTERNS:
        s = pat.sub(rep, s)
    if s != orig:
        f.write_text(s, encoding="utf-8")
        changed.append(str(f.relative_to(ROOT)))

print(f"{len(changed)} files rewritten")
for c in changed[:40]:
    print("  ", c)
