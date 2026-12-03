#!/usr/bin/env python3
"""CI-001/005 port (from BetterSteamTools ctest guard): the build must fail
when test discovery silently breaks — a green CI that ran zero tests is the
worst kind of green.

Reads the trx produced by `dotnet test --logger trx` and counts executed
results. Floor ratchets upward as tests are added; it never drops.

Usage:  python scripts/check-testcount.py path/to/results.trx
Exit 0 = enough tests ran; exit 1 prints the violation.
"""
import sys
import xml.etree.ElementTree as ET

# Measured baseline: 1146 tests (2026-12-03, first run of this guard). Floor
# is baseline minus margin; raise it as the suite grows — never lower it.
MIN_EXECUTED = 1100


def main() -> int:
    if len(sys.argv) < 2:
        print("usage: check-testcount.py results.trx")
        return 2
    tree = ET.parse(sys.argv[1])
    ns = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    results = tree.getroot().findall(".//t:UnitTestResult", ns)
    executed = [r for r in results
                if r.get("outcome") not in (None, "NotExecuted")]
    total = len(results)
    ran = len(executed)
    failed = sum(1 for r in results if r.get("outcome") == "Failed")
    print(f"tests discovered: {total}, executed: {ran}, failed: {failed}")
    if total == 0:
        print("VIOLATION: zero tests discovered — discovery is broken, "
              "this green is meaningless")
        return 1
    if ran < MIN_EXECUTED:
        print(f"VIOLATION: only {ran} tests executed (floor {MIN_EXECUTED}). "
              f"If a project silently stopped running, this is the guard "
              f"firing. Raise the floor when suites grow — never lower it.")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
