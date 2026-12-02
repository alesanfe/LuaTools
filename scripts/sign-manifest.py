#!/usr/bin/env python3
"""SEC-002: sign a latest.toml update manifest with the release Ed25519 key.

Usage:
    python scripts/sign-manifest.py --key <privkey-32B-file> --key-id <id> \
        --manifest <latest.toml> [--expires-in-days 365] [--out signed.toml]

Reads version/path/sha256 from the v1 manifest and emits a v2 manifest carrying the
signature envelope (schemaVersion/keyId/generatedAt/expiresAt/signature).

The canonical payload MUST match ManifestSignature.CanonicalPayload (C#) and the
C++ mirror byte-for-byte — UTF-8, LF, values verbatim (unquoted):

    "luatools-manifest-v1\\n" + schemaVersion + "\\n" + version + "\\n" + path + "\\n"
    + sha256 + "\\n" + keyId + "\\n" + generatedAt + "\\n" + expiresAt + "\\n"

The private key is a raw 32-byte Ed25519 seed. It must live outside every repo
(release secrets / maintainer custody) — never commit it.
"""

import argparse
import base64
import sys
import tomllib
from datetime import datetime, timedelta, timezone
from pathlib import Path

from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PrivateKey
from cryptography.hazmat.primitives import serialization

CANONICAL_DOMAIN = "luatools-manifest-v1"
SCHEMA_VERSION = "1"


def canonical_payload(version: str, path: str, sha256: str,
                      key_id: str, generated_at: str, expires_at: str) -> bytes:
    parts = [CANONICAL_DOMAIN, SCHEMA_VERSION, version, path, sha256,
             key_id, generated_at, expires_at]
    return ("\n".join(parts) + "\n").encode("utf-8")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--key", required=True, type=Path, help="raw 32-byte Ed25519 private key file")
    ap.add_argument("--key-id", required=True, help="keyId written into the manifest and TrustedPublicKeys")
    ap.add_argument("--manifest", required=True, type=Path, help="v1 latest.toml to sign")
    ap.add_argument("--expires-in-days", type=int, default=365, help="manifest lifetime (default 365)")
    ap.add_argument("--out", type=Path, help="output path (default: <manifest>.signed.toml)")
    args = ap.parse_args()

    doc = tomllib.loads(args.manifest.read_text(encoding="utf-8"))
    # Values are signed verbatim as published — no normalization.
    version = str(doc["version"]).strip()
    path = str(doc["path"]).strip()
    sha256 = str(doc["sha256"]).strip().lower()
    for name, val in (("version", version), ("path", path), ("sha256", sha256)):
        if not val:
            print(f"error: manifest missing/empty '{name}'", file=sys.stderr)
            return 2

    def iso_z(dt: datetime) -> str:
        return dt.strftime("%Y-%m-%dT%H:%M:%S.") + f"{dt.microsecond // 1000:03d}Z"

    now = datetime.now(timezone.utc)
    generated_at = iso_z(now)
    expires_at = iso_z(now + timedelta(days=args.expires_in_days))

    key_bytes = args.key.read_bytes()
    if len(key_bytes) != 32:
        print(f"error: private key must be 32 raw bytes, got {len(key_bytes)}", file=sys.stderr)
        return 2
    priv = Ed25519PrivateKey.from_private_bytes(key_bytes)

    payload = canonical_payload(version, path, sha256, args.key_id, generated_at, expires_at)
    signature = base64.b64encode(priv.sign(payload)).decode("ascii")

    out = args.out or args.manifest.with_suffix(".signed.toml")
    out.write_text(
        f'version = "{version}"\n'
        f'path    = "{path}"\n'
        f'sha256  = "{sha256}"\n'
        f'schemaVersion = "{SCHEMA_VERSION}"\n'
        f'keyId   = "{args.key_id}"\n'
        f'generatedAt = "{generated_at}"\n'
        f'expiresAt   = "{expires_at}"\n'
        f'signature   = "{signature}"\n',
        encoding="utf-8", newline="\n")

    print(f"signed {args.manifest} -> {out}")
    print(f"  keyId={args.key_id} expiresAt={expires_at}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
