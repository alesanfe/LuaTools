#!/usr/bin/env python3
"""SUP-003: refresh tools-versions.json with each repo's current latest release tag.

Run before cutting a release so the shipped pins reflect what was actually
published. 'ost' (the nightly channel) is intentionally never pinned — its
purpose is freshness and its manifests are already signed (SEC-002).

Usage: python scripts/update-tool-pins.py [--dry-run]
"""
import json
import sys
import urllib.request
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
PINS_FILE = REPO_ROOT / "tools-versions.json"

# key -> "owner/repo" (mirrors AppConfig + UnlockerService ModeDefinitions)
TOOLS = {
    "depotdownloader": "mendy-tools/DepotDownloaderMod",
    "steamless": "atom0s/Steamless",
    "steamautocrack": "SteamAutoCracks/Steam-auto-crack",
    "plugin": "madoiscool/LTSP",
    "bst": "madoiscool/BetterSteamTools",
    # "ost": "madoiscool/OST-Nightly" — nightly channel: never pin (see file _comment)
}


def latest_tag(repo: str) -> str:
    url = f"https://api.github.com/repos/{repo}/releases/latest"
    req = urllib.request.Request(url, headers={"User-Agent": "luatools-pin-refresh"})
    with urllib.request.urlopen(req, timeout=30) as res:
        return json.load(res)["tag_name"]


def main() -> int:
    dry = "--dry-run" in sys.argv
    doc = json.loads(PINS_FILE.read_text(encoding="utf-8"))
    pins = doc.setdefault("pins", {})
    changed = False
    for key, repo in TOOLS.items():
        try:
            tag = latest_tag(repo)
        except Exception as e:  # noqa: BLE001 — report and keep the old pin
            print(f"WARN {key}: could not resolve {repo} ({e}); keeping {pins.get(key)!r}")
            continue
        if pins.get(key) != tag:
            print(f"{key}: {pins.get(key)!r} -> {tag!r}")
            pins[key] = tag
            changed = True
        else:
            print(f"{key}: {tag!r} (unchanged)")
    if changed and not dry:
        PINS_FILE.write_text(json.dumps(doc, indent=2) + "\n", encoding="utf-8")
        print(f"updated {PINS_FILE}")
    elif not changed:
        print("no changes")
    return 0


if __name__ == "__main__":
    sys.exit(main())
