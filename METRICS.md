# ISO/IEC 25010 metrics — method and data source per characteristic (ISO-001)

Every metric below is reproducible: the data comes from repo artifacts
(diagnostics export, coverage report, CI check output, test run) — not from
a subjective estimate. Record values in release notes.

| Characteristic | Metric | How to compute | Data source |
|---|---|---|---|
| Functional suitability | % of backlog acceptance criteria met | `completed criteria / total criteria` in `BACKLOG.md` | Backlog item checklists |
| Functional suitability | Test pass rate | `dotnet test` summary: passed / total | CI `Test` step output |
| Reliability — fault tolerance | Failure taxonomy coverage | Share of thrown failures classified as `AppFailure` vs raw exceptions | `AppFailure` catch sites (code search) |
| Reliability — recoverability | % of persisted files with atomic write + corrupt fallback | Files under `%AppData%\LuaToolsGui` written via `AtomicFileWriter`/temp+move vs plain `WriteAllText` | Code audit (grep `WriteAllText` in Services) |
| Reliability — recoverability | Crash-recovery proof | Restart-with-pending-queue → Interrupted history entry | `IntegrationTests.Restart_With_Pending_Job…` |
| Security | Mitigated threats / register | Count of threat-register rows whose mitigation column names code that exists | `THREATMODEL.md` |
| Security | Known vulnerabilities | `dotnet list package --vulnerable` count | CI `Vulnerable packages` step |
| Security | Secrets leaked | gitleaks findings; plaintext key material in `settings.json` (must be 0) | CI secrets-scan; `SettingsSecretMigrationTests` |
| Maintainability | Coverage of critical classes | `check-coverage.py` per-class floors | CI `Coverage` step |
| Maintainability | Static analysis debt | Build warnings count (must be 0 — warnings are errors) | CI build |
| Maintainability | Dead resource keys | `check-i18n.py` "dead resource" report | Script output |
| Compatibility | Documented matrix coverage | Rows filled in the compat matrix (PORT-003) | Compat matrix doc |
| Usability — accessibility | a11y lint violations | `check-a11y.py` violation count (must be 0) | CI `i18n + a11y` step |
| Usability — i18n | Untranslated keys | `PENDING_TRANSLATION` set size in `check-i18n.py` | Script output |
| Efficiency | Local operation timings | `download.*`, `retry.*` counters + gauges | `MetricsService` → diagnostics `metrics` section |
| Portability | Windows-coupled surfaces | Count of direct `Registry`/`ProtectedData`/`WinVerifyTrust` call sites outside abstraction seams | Code audit (PORT-001) |

## How to record per release

1. Run `dotnet test` → note pass/total.
2. CI artifacts: `coverage.cobertura.xml` → `check-coverage.py` numbers;
   `sbom/bom.json` component count; `check-i18n`/`check-a11y` outputs.
3. Export a diagnostics package from a healthy machine → `metrics` section
   snapshot (counters/gauges).
4. Copy the values into the release notes' "quality metrics" section.

## Benchmarks (ISO-002) — how to reproduce

Automated micro-benchmarks live in `tests/LuaTools.Tests/Benchmarks.cs`
(`Trait Category=Benchmark`). Each prints `BENCH <name> <median> <unit>` to
the test output — capture with:

```powershell
dotnet test tests/LuaTools.Tests/LuaTools.Tests.csproj `
  -c Release --filter Category=Benchmark --logger "console;verbosity=normal"
```

Rules for comparable numbers:

- **Release build, always.** Debug adds JIT/debugging overhead that
  dominates these micro-measurements and makes cross-machine numbers
  meaningless.
- Each timed operation runs once unmeasured (warmup) then N times; the
  reported value is the **median**, not a single pass. Operations that
  mutate their subject (e.g. `vault.Groom`) are reported as `*_oneshot`
  and are inherently less stable — compare them as orders of magnitude.
- Record machine context next to the numbers: CPU, disk type (NVMe/SATA),
  .NET SDK version (`dotnet --version`). Absolute values shift with
  hardware; trends across releases on the same machine are the signal.
- Run on an idle machine with the app closed — the vault groom bench uses
  temp dirs, not live data, but background load still skews timings.

Cold/warm start is scriptable: `scripts/bench-coldstart.ps1` launches the
real exe N times (isolated `LUATOOLS_DATA_DIR`, onboarding pre-completed —
same env as `GuiE2ETests`) and reports `BENCH cold|warm runK/N: <ms>` plus a
median. `-Mode cold` = fresh profile dir per run, `-Mode warm` = shared
profile (second-launch path). Time-to-main-window-handle is the metric —
first interactive frame, honest proxy for "app is up". Caveat: "cold" still
has OS file-cache/JIT warmth for the binaries; true boot-cold needs a
reboot. Still manual per release: 100-depot query timing and update apply
end-to-end (they need live Steam/backend state).

```powershell
.\scripts\bench-coldstart.ps1 -Runs 5            # cold + warm, Release exe
.\scripts\bench-coldstart.ps1 -Mode cold -Runs 7 # cold only
```

## Recorded snapshots (PERF-004)

Baseline for trend comparisons — each row is one Release-build benchmark run.
"Before/after" comparisons quote the previous snapshot against the newest.

### 2025-07 (SDK 9.0.318, Windows, dev machine)

| BENCH | Median | Unit |
|---|---|---|
| `dedupe_100_concurrent` | 0.3 | ms |
| `sha256_10MB` | 52.5 | ms |
| `sha256_10MB_rate` | 190.3 | MB/s |
| `sha256_100MB` | 416.2 | ms |
| `sha256_100MB_rate` | 240.3 | MB/s |
| `vault_stats_200luas` | 91.8 | ms |
| `vault_groom_200luas_oneshot` | 164.6 | ms |
| `history_10k_deserialize` | 43.9 | ms |

Manual timings (100-depot query, update apply) remain per-release
checkboxes — they need the real app on the target machine. Cold/warm start
is covered by `scripts/bench-coldstart.ps1` (see §Benchmarks above).
