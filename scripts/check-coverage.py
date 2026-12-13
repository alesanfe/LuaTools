#!/usr/bin/env python3
"""TEST-005: coverage gates over coverlet's cobertura.xml.

Ratchet policy: floors are set at the measured baseline so CI fails only on a
REGRESSION. Raise floors toward the backlog targets (70% overall / 85% critical
/ 90% parsers+verifiers) as coverage grows — never lower them.

Usage:  python scripts/check-coverage.py [coverage.cobertura.xml]
Exit 0 = all gates pass; exit 1 prints each violation.
"""
import sys
import xml.etree.ElementTree as ET

# UI-bound or generated code excluded from the overall metric (per the item:
# "excluir código XAML generado y elementos sin lógica"). These still appear in
# critical-class gates — exclusions only shape the app-code average.
EXCLUDE_PREFIXES = (
    "LuaTools.Presentation.Views", "LuaTools.Presentation.ViewModels",
    "LuaTools.Presentation.Resources",
    "System.Text.RegularExpressions.Generated", "LuaTools.Presentation.App",
    "LuaTools.Presentation.Program",
)

# NOTE: ModConflict was removed from the gates — the class no longer exists (mods
# feature removed in the layered restructure). A gate on a dead class can never pass.
# class name -> minimum line rate. Gates at the measured baseline = regression
# floor; the security-critical paths already sit at 85-100%. Raise floors as
# coverage grows toward the backlog targets (85% critical / 90% parsers).
CRITICAL_GATES = {
    "SafeExtractor": 0.85,                      # zip-slip/bomb archive safety
    "ExecutableInspector": 0.85,                # authenticode + hash inspection
    "PayloadVerifier": 0.85,                    # fail-closed payload checks
    "AtomicFileWriter": 0.85,                   # torn-write prevention
    "ManifestSourceSelector": 0.85,             # source selection strategy
    "InFlightGuard": 0.85,                      # single-flight dedup
    "DownloadStateMachine": 0.85,               # legal queue transitions
    "NegativeCacheService": 0.85,               # 404/429 negative caching
    "CircuitBreakerService": 0.85,              # resilience per origin
    "SecureRedirectHandler": 0.85,              # HTTPS downgrade rejection
    "SecureCredentialStore": 0.80,              # DPAPI provider keys
    "QueuePersistence": 0.80,                   # queue snapshot restore
    # ── ratchet floors (measured; raise, never lower) ──
    "DiagnosticsService": 0.78,
    "ConnectivityService": 0.63,
    "RetryPolicy": 0.41,
    "GithubProxy": 0.17,                        # mirror loop untested offline
    "CircuitBreakingHandler": 0.13,
}

OVERALL_GATE = 0.29  # measured baseline (post-exclusion) — ratchet toward 0.70


def class_key(name: str) -> str:
    """'Ns.Foo/<Bar>d__3' or 'Ns.Foo`2' -> 'Foo'."""
    top = name.split("/")[0]
    return top.rsplit(".", 1)[-1].split("`")[0]


def covered_valid(lines) -> tuple[int, int]:
    v = len(lines)
    return sum(1 for l in lines if l.get("hits") != "0"), v


def main() -> int:
    path = sys.argv[1] if len(sys.argv) > 1 else "coverage.cobertura.xml"
    root = ET.parse(path).getroot()

    overall_cov = overall_val = 0
    per_class: dict[str, list[int]] = {}
    for cls in root.iter("class"):
        name = cls.get("name", "")
        lines = cls.find("lines")
        if lines is None:
            continue
        c, v = covered_valid(lines)
        per_class.setdefault(class_key(name), [0, 0])
        per_class[class_key(name)][0] += c
        per_class[class_key(name)][1] += v
        if not name.startswith(EXCLUDE_PREFIXES):
            overall_cov += c
            overall_val += v

    failures = []
    rate = overall_cov / overall_val if overall_val else 0
    print(f"overall (excl. UI/generated): {rate:.1%}  ({overall_cov}/{overall_val})  gate {OVERALL_GATE:.0%}")
    if rate < OVERALL_GATE:
        failures.append(f"overall {rate:.1%} < {OVERALL_GATE:.0%}")

    for prefix, gate in CRITICAL_GATES.items():
        hit = next(((c, v) for k, (c, v) in per_class.items() if k == prefix), None)
        if hit is None:
            failures.append(f"{prefix}: class not found in coverage data")
            continue
        c, v = hit
        r = c / v if v else 0
        status = "OK " if r >= gate else "FAIL"
        print(f"{status} {prefix:<28} {r:>5.1%}  gate {gate:.0%}")
        if r < gate:
            failures.append(f"{prefix} {r:.1%} < {gate:.0%}")

    if failures:
        print("\nCoverage gates FAILED:")
        for f in failures:
            print(" -", f)
        return 1
    print("\nAll coverage gates pass.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
