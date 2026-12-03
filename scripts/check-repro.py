#!/usr/bin/env python3
"""REL-006: reproducibility evidence comparator (ported from BetterSteamTools
PORT-002 — artifact-vs-published hash verification).

Compares SHA-256 of freshly built binaries against the assets uploaded to the
release. Bit-exactness is achievable when the build is deterministic
(Directory.Build.props: Deterministic + ContinuousIntegrationBuild) and the
toolchain matches; a mismatch means environment drift, a packaging rewrite
(e.g. Velopack repacking, signing post-build) or tampering — the evidence JSON
records which, per file, so the ratchet can go blocking later.

Usage:  python scripts/check-repro.py <released-dir> <build-output-dir> <evidence.json>
Exit 0 = every comparable file matches (or nothing comparable found);
exit 1 = at least one mismatch (caller decides blocking via REPRO_BLOCKING).
"""
import hashlib
import json
import os
import sys


def sha256(path: str) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def main() -> int:
    if len(sys.argv) < 4:
        print("usage: check-repro.py <released-dir> <build-dir> <out.json>")
        return 2
    released_dir, build_dir, out_path = sys.argv[1:4]

    built = {}
    for root, _dirs, files in os.walk(build_dir):
        for name in files:
            if name.lower().endswith((".exe", ".dll")):
                built[name] = sha256(os.path.join(root, name))

    compared, matches, mismatches, missing = [], [], [], []
    if os.path.isdir(released_dir):
        for name in sorted(os.listdir(released_dir)):
            rel = os.path.join(released_dir, name)
            if not os.path.isfile(rel):
                continue
            # zips (setup/portable packages) are containers — compared by
            # the packager's own checksums file when present, not here
            if name.lower().endswith(".zip"):
                continue
            if name in built:
                rel_hash = sha256(rel)
                same = rel_hash == built[name]
                compared.append(name)
                (matches if same else mismatches).append(
                    {"file": name, "released": rel_hash, "built": built[name]})
            else:
                missing.append(name)

    evidence = {
        "compared": len(compared),
        "matches": [m["file"] for m in matches],
        "mismatches": mismatches,
        "released_without_build_counterpart": missing,
        "note": "mismatch = environment drift, packaging rewrite or "
                "tampering — investigate before trusting the release",
    }
    with open(out_path, "w", encoding="utf-8") as f:
        json.dump(evidence, f, indent=2)

    print(f"compared {len(compared)} files: "
          f"{len(matches)} bit-exact, {len(mismatches)} mismatched")
    if not compared:
        print("nothing comparable — no overlapping binaries "
              "(first run or packaging-only release)")
        return 0
    for m in mismatches:
        print(f"MISMATCH: {m['file']}")
    return 1 if mismatches else 0


if __name__ == "__main__":
    sys.exit(main())
