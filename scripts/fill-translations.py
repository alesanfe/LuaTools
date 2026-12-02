#!/usr/bin/env python3
"""SET-001: fill locale resx files with the keys they are missing relative to
Strings.resx, translating via the free Google Translate endpoint (client=gtx).

- Batches ~25 single-line strings per request (joined by '\n' — the endpoint
  preserves line boundaries).
- Multi-line source strings are translated one by one.
- Every translation is validated: the multiset of {N}/{N:fmt} placeholders must
  match the source; mismatches fall back to an individual retry, then are
  reported (and skipped) so nothing silently ships broken format strings.
- Respects the existing one-line <data ... xml:space="preserve"><value/> form
  and XML-escapes values.

Usage: python scripts/fill-translations.py [--locale de] [--dry-run]
"""
import glob
import json
import os
import re
import sys
import time
import urllib.parse
import urllib.request
import xml.etree.ElementTree as ET
from xml.sax.saxutils import escape

RES_DIR = os.path.join("src", "LuaTools.Presentation.Wpf", "Resources")
BASE = os.path.join(RES_DIR, "Strings.resx")
BATCH = 25

# resx filename suffix -> google translate target code
LOCALE_MAP = {
    "es-419": "es", "pt-BR": "pt", "pt-PT": "pt-PT",
    "zh-Hans": "zh-CN", "zh-Hant": "zh-TW", "nb": "no",
}
PH_RE = re.compile(r"\{[^{}]*\}")


def load(path):
    tree = ET.parse(path)
    return {d.get("name"): (d.find("value").text or "")
            for d in tree.getroot().findall("data")}


def gtx(text, tl, retries=3):
    url = "https://translate.googleapis.com/translate_a/single?" + urllib.parse.urlencode(
        {"client": "gtx", "sl": "en", "tl": tl, "dt": "t", "q": text})
    for attempt in range(retries):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
            data = json.loads(urllib.request.urlopen(req, timeout=20).read())
            return "".join(seg[0] for seg in data[0])
        except Exception:
            time.sleep(1.5 * (attempt + 1))
    return None


def placeholders_ok(src, dst):
    return sorted(PH_RE.findall(src)) == sorted(PH_RE.findall(dst))


def restore_edge_whitespace(src, dst):
    """MT strips structural edge whitespace; the resx stores it deliberately
    (e.g. ' and {0} more' is concatenated). Re-apply the source's edges."""
    lead = len(src) - len(src.lstrip())
    trail = len(src) - len(src.rstrip())
    return src[:lead] + dst.strip() + (src[len(src) - trail:] if trail else "")


def translate_one(src, tl):
    out = gtx(src, tl)
    if out is None:
        return None
    out = restore_edge_whitespace(src, out)
    return out if placeholders_ok(src, out) else None


def translate_batch(texts, tl):
    """Return dict src->translation for the batch; strings that fail validation
    or line-alignment are retried individually, then reported as failures."""
    joined = "\n".join(texts)
    out = gtx(joined, tl)
    result, failures = {}, []
    if out is not None and out.count("\n") == len(texts) - 1:
        lines = out.split("\n")
        if len(lines) == len(texts):
            for src, dst in zip(texts, lines):
                dst = restore_edge_whitespace(src, dst)
                if placeholders_ok(src, dst):
                    result[src] = dst
                else:
                    failures.append(src)
            return result, failures
    # alignment broke — do them individually
    failures = []
    for src in texts:
        dst = translate_one(src, tl)
        if dst is None:
            failures.append(src)
        else:
            result[src] = dst
    return result, failures


def insert(path, items):
    """Append <data> lines before </root>."""
    with open(path, encoding="utf-8") as f:
        text = f.read()
    lines = []
    for name, value in items:
        v = escape(value)
        lines.append(f'  <data name="{name}" xml:space="preserve"><value>{v}</value></data>')
    assert "</root>" in text
    text = text.replace("</root>", "\n".join(lines) + "\n</root>")
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text)


def main():
    only = None
    dry = "--dry-run" in sys.argv
    if "--locale" in sys.argv:
        only = sys.argv[sys.argv.index("--locale") + 1]

    base = load(BASE)
    files = sorted(glob.glob(os.path.join(RES_DIR, "Strings.*.resx")))
    files = [f for f in files if "qps-ploc" not in f]
    if only:
        files = [f for f in files if f"Strings.{only}.resx" in f]
        assert files, only

    total_written = 0
    all_failures = {}
    for path in files:
        loc = os.path.basename(path)[len("Strings."):-len(".resx")]
        tl = LOCALE_MAP.get(loc, loc)
        have = load(path)
        missing = [(k, base[k]) for k in base if k not in have]
        if not missing:
            print(f"{loc}: complete ({len(have)} keys)")
            continue
        singles = [(k, v) for k, v in missing if "\n" not in v]
        multis = [(k, v) for k, v in missing if "\n" in v]
        print(f"{loc}: {len(missing)} missing ({len(multis)} multiline) -> tl={tl}")
        translated = {}
        fails = []
        for i in range(0, len(singles), BATCH):
            chunk = singles[i:i + BATCH]
            res, f = translate_batch([v for _, v in chunk], tl)
            # Several keys may share one English source (e.g. "Fixes") — a dict
            # keyed on the source would silently drop all but one of them.
            by_src = {}
            for k, v in chunk:
                by_src.setdefault(v, []).append(k)
            for src, dst in res.items():
                for k in by_src[src]:
                    translated[k] = dst
            fails += [k for v in f for k in by_src[v]]
            time.sleep(0.4)
        for k, v in multis:
            dst = translate_one(v, tl)
            if dst is None:
                fails.append(k)
            else:
                translated[k] = dst
            time.sleep(0.4)
        if fails:
            all_failures[loc] = fails
            print(f"   !! {len(fails)} untranslated (placeholder mismatch): {fails[:5]}")
        if not dry:
            # deterministic order = base order
            ordered = [(k, translated[k]) for k in base if k in translated]
            insert(path, ordered)
            total_written += len(ordered)
            print(f"   wrote {len(ordered)} keys")

    if all_failures:
        print("\nFAILURES:", json.dumps(all_failures, indent=1))
        return 1
    print(f"\ndone — {total_written} key(s) written")
    return 0


if __name__ == "__main__":
    sys.exit(main())
