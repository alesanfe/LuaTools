#!/usr/bin/env python3
"""SUP-002: generate a CycloneDX SBOM for LuaTools.

Components:
  - NuGet packages (top-level + transitive) via `dotnet list package --format json`.
  - Supplemental components (C++ libs, external tools, downloaded executables)
    from sbom/supplemental.json — each with name, version, supplier, and optional
    SHA-256 where a pinned binary exists.

Usage:
    python scripts/gen-sbom.py [output-path]   # default: sbom/bom.json
"""
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
CSPROJ = ROOT / "src" / "LuaTools.Presentation.Wpf" / "LuaTools.Presentation.Wpf.csproj"
SUPPLEMENTAL = ROOT / "sbom" / "supplemental.json"
# NuGet global-packages cache: <id>/<ver>/<id>.<ver>.nupkg.sha512 holds the
# base64 sha512 of the exact nupkg that was restored — emitted as CycloneDX
# SHA-512 content (same encoding CycloneDX-dotnet uses). Missing files are
# skipped, not fatal: a package restored from a source without a cache copy
# (local feed, fallback folder) still belongs in the BOM.
NUGET_CACHE = Path.home() / ".nuget" / "packages"


def nupkg_sha512(name: str, version: str) -> str | None:
    if not version:
        return None
    f = NUGET_CACHE / name.lower() / version / f"{name.lower()}.{version}.nupkg.sha512"
    try:
        return f.read_text(encoding="ascii").strip() or None
    except OSError:
        return None


def nuget_components() -> list[dict]:
    out = subprocess.run(
        ["dotnet", "list", str(CSPROJ), "package", "--include-transitive", "--format", "json"],
        capture_output=True, text=True, check=True,
    ).stdout
    # The CLI prints a preamble line before the JSON on some versions; find the first '{'.
    data = json.loads(out[out.index("{"):])
    comps = []
    for project in data.get("projects", []):
        for fw in project.get("frameworks", []):
            for section, scope in (("topLevelPackages", "required"), ("transitivePackages", "required")):
                for pkg in fw.get(section, []):
                    name = pkg["id"]
                    ver = pkg.get("resolvedVersion") or pkg.get("requestedVersion") or ""
                    purl = f"pkg:nuget/{name}@{ver}"
                    comp = {
                        "type": "library",
                        "bom-ref": purl,
                        "name": name,
                        "version": ver,
                        "scope": scope,
                        "purl": purl,
                    }
                    if section == "transitivePackages":
                        comp["properties"] = [{"name": "cdx:npm:package:transitive", "value": "true"}]
                    if sha := nupkg_sha512(name, ver):
                        comp["hashes"] = [{"alg": "SHA-512", "content": sha}]
                    comps.append(comp)
    # dedupe by bom-ref (multi-targeting repeats packages)
    seen, uniq = set(), []
    for c in comps:
        if c["bom-ref"] not in seen:
            seen.add(c["bom-ref"])
            uniq.append(c)
    return sorted(uniq, key=lambda c: c["name"].lower())


def supplemental_components() -> list[dict]:
    if not SUPPLEMENTAL.exists():
        return []
    return json.loads(SUPPLEMENTAL.read_text(encoding="utf-8-sig"))["components"]


def main() -> int:
    out_path = Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "sbom" / "bom.json"
    comps = nuget_components() + supplemental_components()
    bom = {
        "bomFormat": "CycloneDX",
        "specVersion": "1.5",
        "serialNumber": "urn:uuid:" + str(__import__("uuid").uuid5(
            __import__("uuid").NAMESPACE_URL, "luatools/sbom")),
        "version": 1,
        "metadata": {
            "component": {
                "type": "application",
                "bom-ref": "pkg:github/madoiscool/LuaTools",
                "name": "LuaTools",
                "supplier": {"name": "LuaTools project"},
            },
            "tools": [{"vendor": "LuaTools", "name": "gen-sbom.py"}],
        },
        "components": comps,
    }
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(bom, indent=2) + "\n", encoding="utf-8")
    hashed = sum(1 for c in comps if "hashes" in c)
    print(f"SBOM written: {out_path} ({len(comps)} components, {hashed} with SHA-512)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
