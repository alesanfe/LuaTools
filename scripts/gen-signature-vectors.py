#!/usr/bin/env python3
"""Regenerate BetterSteamTools' ManifestSignatureVectors.h from the shared SEC-002 vectors.

Source of truth: contracts/examples/manifest-signatures.json in this repo.
Target:         ../BetterSteamTools/src/Utils/Update/ManifestSignatureVectors.h
                (override with --out). The C++ self-test in AppUpdater.cpp reads it.

Usage:  python scripts/gen-signature-vectors.py [--out PATH]
"""
import argparse
import json
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_OUT = REPO_ROOT.parent / "BetterSteamTools" / "src" / "Utils" / "Update" / "ManifestSignatureVectors.h"
JSON_PATH = REPO_ROOT / "contracts" / "examples" / "manifest-signatures.json"

STATUS = {
    "Unsigned": "Status::Unsigned",
    "Valid": "Status::Valid",
    "UnknownKey": "Status::UnknownKey",
    "BadSignature": "Status::BadSignature",
    "Expired": "Status::Expired",
    "Malformed": "Status::Malformed",
    "UnsupportedVersion": "Status::UnsupportedVersion",
}
KEYS = ["schemaVersion", "version", "path", "sha256", "keyId", "generatedAt", "expiresAt"]


def cstr(s: str) -> str:
    # JSON string escaping is valid C escaping for these ASCII values.
    return json.dumps(s)


def render(doc: dict) -> str:
    lines = [
        "// GENERATED FILE — do not edit.",
        "// Source: contracts/examples/manifest-signatures.json (LuaTools repo), the shared",
        "// SEC-002 Ed25519 vectors. Regenerate with scripts/gen-signature-vectors.py.",
        "#pragma once",
        '#include "ManifestSignature.h"',
        "",
        "namespace ManifestSignature {",
        "struct SharedVector {",
        "    const char* name;",
        *[f"    const char* {k};" for k in KEYS],
        "    const char* signature;",
        "    const char* publicKeyB64;",
        "    Status expected;",
        "};",
        "",
        "static const SharedVector kSharedVectors[] = {",
    ]
    for v in doc["vectors"]:
        f = v["fields"]
        vals = (
            [cstr(v["name"])]
            + [cstr(f.get(k, "")) for k in KEYS]
            + [cstr(v.get("signatureB64", "")), cstr(v["publicKeyB64"]), STATUS[v["expected"]]]
        )
        lines.append("    {" + ", ".join(vals) + "},")
    lines += [
        "};",
        "static const size_t kSharedVectorCount = sizeof(kSharedVectors) / sizeof(kSharedVectors[0]);",
        "}",
    ]
    return "\n".join(lines) + "\n"


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--out", type=Path, default=DEFAULT_OUT)
    args = ap.parse_args()

    doc = json.loads(JSON_PATH.read_text(encoding="utf-8"))
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(render(doc), encoding="utf-8", newline="\n")
    print(f"wrote {args.out} ({len(doc['vectors'])} vectors)")


if __name__ == "__main__":
    main()
