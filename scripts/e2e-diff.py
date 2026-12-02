#!/usr/bin/env python3
"""TEST-001: diff artifacts/e2e-screenshots/current against baseline.

Layout:
    artifacts/e2e-screenshots/
        baseline/   reviewed-good captures (promoted via --accept)
        current/    last E2E run's captures (written by GuiE2ETests)
        diff/       per-file heatmaps + report.md generated here

Usage:
    python scripts/e2e-diff.py            # compare current vs baseline, write diff/ + report.md
    python scripts/e2e-diff.py --accept   # promote current -> baseline (after visual review)

Requires Pillow (pixel diffs). Exit code is always 0 for compare — the report is
the review artifact; a CI gate can assert on "changed" rows if one is ever wanted.
"""

import os
import shutil
import sys

ROOT = os.path.join("artifacts", "e2e-screenshots")
BASELINE = os.path.join(ROOT, "baseline")
CURRENT = os.path.join(ROOT, "current")
DIFF = os.path.join(ROOT, "diff")

# Channel-magnitude threshold per pixel before it counts as "changed" — absorbs
# sub-pixel font-rendering noise (ClearType hinting varies run to run) without
# hiding real layout shifts.
PIXEL_TOLERANCE = 24


def pngs(folder):
    if not os.path.isdir(folder):
        return []
    return sorted(f for f in os.listdir(folder) if f.lower().endswith(".png"))


def pixel_diff(base_path, cur_path, diff_path):
    """Returns (changed_pct, status) and writes a magenta heatmap of changed pixels."""
    from PIL import Image, ImageChops

    base = Image.open(base_path).convert("RGB")
    cur = Image.open(cur_path).convert("RGB")
    if base.size != cur.size:
        return 100.0, "RESIZED %s -> %s" % (base.size, cur.size)

    delta = ImageChops.difference(base, cur)
    px = delta.load()
    w, h = base.size
    changed = 0
    heat = Image.new("RGB", (w, h))
    hpx = heat.load()
    for y in range(h):
        for x in range(w):
            r, g, b = px[x, y]
            if max(r, g, b) > PIXEL_TOLERANCE:
                changed += 1
                hpx[x, y] = (255, 0, 255)
            else:
                c = cur.load()
                hpx[x, y] = c[x, y]  # keep context faint in the heatmap
    heat.save(diff_path)
    return 100.0 * changed / (w * h), None


def main(argv):
    if "--accept" in argv:
        if not os.path.isdir(CURRENT):
            print("nothing to accept: %s does not exist (run the E2E suite first)" % CURRENT)
            return 1
        shutil.rmtree(BASELINE, ignore_errors=True)
        shutil.copytree(CURRENT, BASELINE)
        print("baseline updated: %d captures -> %s" % (len(pngs(BASELINE)), BASELINE))
        return 0

    if not os.path.isdir(CURRENT):
        print("no current captures: run GuiE2ETests first")
        return 1

    os.makedirs(DIFF, exist_ok=True)
    for stale in pngs(DIFF):
        os.remove(os.path.join(DIFF, stale))

    base_files, cur_files = set(pngs(BASELINE)), set(pngs(CURRENT))
    rows = []
    for name in sorted(base_files | cur_files):
        if name not in cur_files:
            rows.append((name, "REMOVED", "in baseline but not captured this run"))
            continue
        if name not in base_files:
            rows.append((name, "NEW", "no baseline yet — --accept after review"))
            continue
        try:
            pct, resized = pixel_diff(
                os.path.join(BASELINE, name), os.path.join(CURRENT, name),
                os.path.join(DIFF, name))
        except Exception as ex:  # unreadable PNG — report, never crash the review
            rows.append((name, "ERROR", str(ex)))
            continue
        status = resized or ("OK" if pct == 0 else "CHANGED %.2f%%" % pct)
        rows.append((name, status, "diff/" + name if pct else ""))

    report = ["# e2e-screenshots diff report", "",
              "| capture | status | note |", "|---|---|---|"]
    for name, status, note in rows:
        report.append("| %s | %s | %s |" % (name, status, note))
    report += ["", "%d compared · %d changed · %d new · %d removed" % (
        sum(1 for r in rows if r[1] == "OK" or r[1].startswith("CHANGED") or r[1].startswith("RESIZED")),
        sum(1 for r in rows if r[1].startswith("CHANGED") or r[1].startswith("RESIZED")),
        sum(1 for r in rows if r[1] == "NEW"),
        sum(1 for r in rows if r[1] == "REMOVED"))]
    out = os.path.join(DIFF, "report.md")
    with open(out, "w", encoding="utf-8") as f:
        f.write("\n".join(report) + "\n")
    print("\n".join(report))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
