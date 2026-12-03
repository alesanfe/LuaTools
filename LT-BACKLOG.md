# LT-BACKLOG — backlog técnico competitivo

> Estado por ticket: `[ ]` pendiente · `[~]` parcial · `[x]` hecho · `[!]` bloqueado.
> Spec completa: propuesta de backlog por épicas (sesión comparativa vs competidores).
> Límites del producto: sin DLC unlockers, sin spoofing, sin evasión de propiedad,
> sin extracción de credenciales, sin fuentes no autorizadas.

## Seguimiento

| Ticket | Alcance | Estado |
|---|---|---|
| LT-ACF-001 | Modelo tipado `appmanifest_*.acf` + parser/serializer VDF-texto con round-trip | [x] `TextVdf`+`SteamAppManifest` (Domain/AppInfo): ordenado, duplicados, casing, desconocidos, strict+lenient |
| LT-ACF-002 | Escritor ACF transaccional (temp→validar→backup→replace atómico→rollback) | [x] `AppManifestStore.UpdateAsync`: lock exclusivo → validar → diff/dry-run → TOCTOU hash → backup versionado → `AtomicFileWriter` → re-validación → rollback |
| LT-ACF-003 | Actualización post-descarga depot (buildid/manifests/SizeOnDisk) | [x] `ReconcileManifestAsync`: gids+size de `InstalledDepots` y `SizeOnDisk` = Σ sizes reales (`SumDepotSizes`) — solo cuando outDir == installdir real; buildid/StateFlags/LastOwner intactos por diseño |
| LT-ACF-004 | Reconciliación con Steam (detectar cambios externos) | [x] `SteamLibraryService.EnumerateManifests` + `ManifestReconciler` (snapshot persistido `manifest-watch.json`; Added/Removed/BuildUpdated/InstallDirMoved/DepotsChanged/StateChanged; baseline silenciosa; manifest corrupto conserva baseline — no falso Removed). Cableado: scan al arranque + cada 15 min desde App.StartBackgroundWork → NotificationCenter (una notificación por batch, cap 8 líneas); ReadOnlySession lo salta |
| LT-KEYS-001 | Proveedor local `config.vdf` (consentimiento, provenance, toggle) | [x] `ConfigVdfDepotKeyProvider` (prioridad 20): consentimiento vía `Settings.LocalDepotKeys` (default ON, OFF→Disabled), provenance en `DepotKeySourceNote` |
| LT-KEYS-002 | Cadena `IDepotKeyProvider` tipada con prioridades | [x] `IDepotKeyProvider`+`DepotKeyResolver`: prioridades (lua 10 > config-vdf 20), first-wins por depot, validación 64-char, estados Ok/Unavailable/Malformed/Disabled, provenance sin secretos; `DepotDownloaderService.ResolveKeys(Detailed)` delega |
| LT-KEYS-003 | Auditoría de exposición de secretos (canarios en tests) | [x] `LogRedactor` cubre `depotkey|decryptionkey|manifestkey`; canarios en `AtomicFileWriterTests` |
| LT-QUEUE-001 | Paralelismo configurable (límites por proveedor/disco/host) | [x] `QueueConcurrencyPolicy` en el pump: global + por kind + por disco (raíz de `OutputPath`) + por host (vía `Job.Source` — cada source nombra una familia de backend). Settings `MaxConcurrent*` re-leídos por ciclo; Depot default 1. Bonus: el empty-check de settings.json pasó a reflexión — ya no puede dejar campos huérfanos |
| LT-QUEUE-002 | Persistencia de cola por transición | [x] `SchedulePersist` — debounce 250 ms en `OnItemPropertyChanged(Status)`: TODA transición (Downloading/AwaitingConfirmation/Installing/Paused/Retrying) aterriza en queue.json, no solo enqueue/remove/finish |
| LT-QUEUE-003 | Pausa/reanudación real por proveedor | [x] Checkpoints en snapshot: `completedDepots` persistido por item Depot; el resume restaura depots verificados + `NeedsValidate` siempre (el depot interrumpido se re-hashea). Otros providers no tienen trabajo parcial resumible |
| LT-QUEUE-004 | Política de reintentos por clase de error | [x] `DownloadRetryPolicy.IsRetryable` delega en `FailureClassifier` — una sola tabla de transiency para retry + códigos de fallo (429/5xx/red/timeout/IO retriable; aborts/4xx/denied/desconocidos no). Backoff 10/20/40s acotado |
| LT-QUEUE-005 | Grafo de operaciones | [x] `DownloadJob.DependsOn`/`JobSpec.dependsOn` — gate pre-política en el pump (dep activo→espera, dep Failed/Cancelled→cancela con `Downloads_Err_Dependency`, dep ausente→satisfecho), ciclo (self/transitivo) falla en Enqueue, cascada de cancelaciones, edges persisten en rebuild |
| LT-LOCK-001 | Locks por recurso (shared/exclusive, orden, timeout) | [x] `ResourceLockService`: reader/writer por recurso, preferencia de escritor, timeout+cancelación |
| LT-LOCK-002 | Exclusión entre instancias | [x] `ReadOnlySession` + `--read-only`/`LUATOOLS_READONLY=1`: la 2ª instancia abre como viewer (lee stores, toda escritura en Settings/QueuePersistence/LuaVault-index/ManifestReconciler/StoreRepair es no-op) en vez de morir |
| LT-VAULT-001..004 | Identidad de contenido, GC, verificación, cuotas | [x] `LuaVault`: hash-addressed (identidad), `Groom` (orphans→borrar, corrupt→cuarentena→borrar, LRU→cap) lanzado al arranque y desde Settings, verify SHA-256 en `Apply`/`CollectStats`/`Groom`, cap `LuaVaultMaxBytes` |
| LT-DIAG-001 | Errores tipados con códigos estables | [x] `AppFailure.FromException` clasifica (http/api/net/timeout/io/abort/unexpected) con transiency alineada a la política de reintentos; `DownloadItem.Failure` viaja a `DownloadHistoryRecord.FailureCode` (persistido) y a la métrica `download.failure{code}` |
| LT-DIAG-002 | Activity Center | [x] Downloads page es el centro unificado: cola viva (ItemsView) + historial persistido (Queue.History) con provenance, context menu (copy appid/correlation/show-in-folder) y badge de `FailureCode` tipado (DIAG-001) por fila |
| LT-DIAG-003 | Paquete de diagnóstico sanitizado | [x] `DescribeContents` preview + `DescribeExclusions` formal; ambas viajan en `inventory.txt` |
| LT-SEC-001 | Modelo de amenazas | [x] `THREATMODEL.md` — filas añadidas: ACF/TOCTOU (lock+hash+rollback), plugin frontend/loader (sha256 de assets + dllMatches), credenciales steamcmd (stdin+DPAPI), segunda instancia read-only, SUP-003 ejecutado |
| LT-SEC-002 | Sandbox y permisos de plugins | [x] Documentado en THREATMODEL: el plugin corre DENTRO del contexto de Steam/webhelper — el aislamiento no es posible desde el GUI; la frontera real es verificación de supply-chain (sha256 por asset + dllMatches por DLL). Diseño, no pendiente |
| LT-SEC-003 | Endurecimiento de procesos externos | [x] `ArgumentList` + timeouts ya en uso; SUP-003 hecho: `ExeSha256` en provenance + `VerifyManagedExe` (Mismatch→rechaza run en DepotDownloader) + `SteamCmdLocator.Verify` (managed=hash-pin, ajeno=firma Valve; bloquea en provider y login); árbol de procesos: `KillTree(entireProcessTree: true)` + `ProcessTreeTests` (nieto `timeout.exe` muere con el padre) |
| LT-SEC-004 | Cadena de suministro (SBOM, firmas, checksums) | [~] `gen-sbom.py` + release adjunta `bom.json` y `SHA256SUMS.txt` post-firma. **Pipeline Authenticode verificado end-to-end local** (self-signed: mint→sign→verify OK). Rutas de firma real listas para activar en ~15 min: job `signpath:` dormido en release.yml + `signing/artifact-configuration.xml` (SignPath Foundation, gratis OSS aprobado — solo signup + 2 secretos/vars), o cert CA→job `sign` existente (`set-signing-secrets.ps1`), o Azure Trusted Signing. RUNBOOK documenta los 3 caminos. Solo queda la decisión/signup del maintainer |
| LT-DATA-001..003 | Esquema persistente, migraciones, reparación | [x] `StoreHealthService` — audit unificado (Missing/Ok/LegacyFormat/TooNew/Corrupt por sonda, globs incluidos) + `Repair` en cuarentena `.corrupt-<ts>` preservando bytes; probes por defecto cubren los stores de AppData |
| LT-CLI-001 | Comandos básicos completos | [x] `status/queue/cache/diagnostics/config/manifests/auth status/update rollback` — presencia de credenciales sin valores, lecturas nunca mutan |
| LT-CLI-002 | `--dry-run` global | [x] Flag global `--dry-run`/`-n`: `queue clear` (reporta count, no borra), `cache groom` (ya lo tenía), `manifests fetch` (intención sin sesión/red), `diagnostics export` (recolecta + reporta, no escribe zip). Help actualizado |
| LT-UI-001..003 | Dashboard, centro de notificaciones, temas | [x] 001 Home existe (dashboard). 002: `NotificationCenter` (feed retenido cap 100, newest-first, unread → badge `InfoBadge` en el nav) al que `ToastService` reporta en Show/ShowAction + página `NotificationsView` (mark-read al abrir, Clear all). 003 temas: **dark-only por diseño** (ThemesDictionary Theme=Dark; los brushes están afinados a oscuro) — decisión documentada, no un hueco |
| LT-A11Y-001..003 | Teclado, lectores, escalado | [x] auditoría e2e + nombres + LiveSetting + pseudoloc + lint (`check-a11y.py`) |
| LT-I18N-001..002 | Cobertura y calidad de locales | [x] paridad 30×815 exigida + guards marca/placeholders/hardcoded |
| LT-TEST-001..005 | Unitarias, integración, E2E, adversariales, rendimiento | [~] 942 tests + e2e + benchmarks; `SteamFixture` compartido (árbol real: libraryfolders/appmanifest/config.vdf/stplug-in, multi-librería) adoptado; casos adversariales ampliados (MO2 nombres vacíos, binario, JSON truncado/escalar); CI con format-gate whitespace/EOL/charset |
| LT-CI-001..003 | Pipeline, matriz, releases firmadas | [~] ci.yml (format-gate + tests + coverage + i18n/a11y + SBOM + vulnerable-pkgs) + release.yml (SBOM + firma condicional + SHA256SUMS post-firma) + codeql.yml + dependabot.yml. Solo falta el certificado para activar el firmado |
| LT-UPDATE-001 | Canales de actualización + rollback | [x] `UpdateChannel` (stable/beta→prerelease Velopack, normalize estricto) + managers perezosos (VelopackLocator solo al primer check) + `UpdateRollbackStore` (punto registrado al aplicar) + `RollbackAsync` (feed→asset por versión, `UpdateInfo(isDowngrade)`, **mismo consenso multi-repo** — un mirror hostil no puede "ayudar" a un downgrade) + `update rollback` CLI [--dry-run] |
| LT-LINUX-001..003 | Análisis, núcleo portable, UI multiplataforma | [~] 001+002 hechos y **verificados en Linux real (WSL)**: `Domain`+`Application` compilan `net8.0` limpio; `Infrastructure` pasa a dual-target `net8.0;net8.0-windows` — el target neutro declara `[SupportedOSPlatform("windows")]` a nivel ensamblado (`PlatformBoundary.cs`), así la frontera de plataforma queda **gated por el compilador** (70 sitios CA1416 — Registry/DPAPI/Velopack — ya detrás de ports). `PORTABILITY.md` lista el catálogo exacto de APIs a reimplementar. 003 **desbloqueado por decisión del maintainer** — ADR-0018: analizados nicetrykiddo/LuaToolsLinux (+32) y Kanax01/LuaTools-Linux (+34); merge imposible (usan el monolito viejo), incorporación = port selectivo en 6 slices. Slice 1 hecho: LinuxSteamLocator (12 tests). Slice 2 hecho: LinuxDepotKeySync — merge de decryption keys a config.vdf como transformación pura byte-preservante (Latin1, newline detectado, conflicto aborta todo el merge, tokenizer con positions, 7 tests); shell IO pendiente de cablear. Slice 3 hecho: LinuxSlssteamConfig — cirugía AdditionalApps block-scoped (endurecida vs referencia: removals solo dentro del bloque) + template AceSLS + flag LinuxSlssteamIntegration (9 tests). Slice 4 núcleo: FixJournal+Validator — revert paranoico puro (user-data guard, backup hash, traversal, duplicados, ownership; 10 tests); apply/revert shell pendiente. Slices 5+6 hechos: host Avalonia funcional (detección Steam, key-sync preview/apply con backup+guard, SLSsteam status) compilando 0 errores — la puerta CA1416 cazó y forzó la migración correcta de la lógica pura a Domain.Linux; watchdog settle/cooldown puro (7 tests); installer.sh + desktop entry + gitattributes LF |
| LT-DEBT-001..006 | Deuda transversal (excepciones, cancelación, config, capas, IClock/IFileSystem, IDs) | [~] IClock/IFileSystem/IUiMarshaller inyectados. Wall-clock cerrado: los sellos de historial se toman con `_clock.UtcNow` en los sitios del installer, `NotificationCenter`/`SettingsViewModel` (validated-at, nombre de ZIP de diagnóstico) usan IClock, y el `PluginLog` estático expone `Now`/`SetNowForTests` como seam. Residual intencional: throttles/elapsed-guards en VMs (no son dato testeable) y el fallback `UtcNow` de `AddHistory`/`LaunchMod.SavedAt` para llamantes sin reloj. Contraste WCAG auditado → CI (`check-contrast.py`: FaintTextBrush 2:1→6.25:1, iconos decorativos → `GhostIconBrush`); resto continuo |
| LT-REL-006..008 | Reproducibilidad verificada + guardia de tests + auditoría jsDelivr | [x] Portado del fork BetterSteamTools: `ContinuousIntegrationBuild`+`Deterministic` en props y job `reproducibility` en release.yml (rebuild del tag + diff SHA-256 vs assets publicados, evidencia JSON, ratchet report-only→`REPRO_BLOCKING`) · `check-testcount.py` — el build falla si discovery se rompe (floor 1100/1146, patrón CI-001/005) · REL-007 audit: jsDelivr cachea branches ~12h sin bypass — documentado en `GithubProxy.TryJsdelivr` con consumidores auditados (hardware list: TTL local domina; ManifestHub: degradación graceful como último mirror) |
| LT-UNLOCK-001 | Inventario BST→LuaTools con refs de código | [x] `adr/ADR-0017` — tabla capacidad→ref→clase→estado verificada contra `BetterSteamTools/src` (LuaConfig.cpp:292/341, AppTicket.h, extract_tickets.cpp, Hooks_*) |
| LT-UNLOCK-002 | Modelo tipado de tickets | [x] `Domain/Tickets/TicketRecord` — mecanismo/ids long/sha256/origen, `JsonExtensionData` round-trip de campos desconocidos, precision test steamid-scale |
| LT-UNLOCK-003 | Inspección segura | [x] `TicketInspector` — metadata-only desde lua parseado, hashes nunca valores, `FindDuplicates` por hash |
| LT-UNLOCK-004 | extract_tickets | [!] **bloqueada tras puerta LT-UNLOCK-016** — scaffolding de flags/estados presente, cero implementación activa |
| LT-TEST-FLAKE-2 | ManifestFetchChainWireTests.Primary_Up: carrera de timing bajo carga paralela (13s/retry-dependent, 3/3 aislado) — misma clase que AppFailureTests |
| LT-UNLOCK-005 | Denuvo tickets | [~] detección+inspección hechas (`TicketFormatDetection` — ambigüedad explícita, nunca compatibilidad adivinada); aplicación bloqueada |
| LT-UNLOCK-006 | SteamStub | [~] detección read-only `.bind` PE (`SteamStubDetection` — truncado→ambiguo, nunca negativo falso); apply path sigue siendo Steamless externo |
| LT-UNLOCK-007 | Family sharing | [!] bloqueada — decisiones de alcance sin resolver, registrada |
| LT-UNLOCK-008 | Online-fix | [!] bloqueada — diseño condicionado a la puerta, registrada |
| LT-UNLOCK-009/010 | setAppTicket/setlegacycdkey fases A | [x] reconocimiento+clasificación en parser (`LuaCallScanner`), metadata-only (sha256+shape, valores jamás en modelo), case-insensitive como BST. Fases B/C bloqueadas |
| LT-UNLOCK-011 | Round-trip compatibilidad | [x] golden tests: editar pins/depots preserva líneas restringidas+desconocidas+comentarios+CRLF, reparse conserva inventario, exactamente-una-línea-cambia |
| LT-UNLOCK-012 | Modo compatibilidad restringida | [x] `LuaFunctionState`×6 + `LuaFunctionCatalog` hechos (blocked≠descartada, `MayApply` choke-point); superficie XAML en Builds: sección plegable con función/estado/línea/shape, i18n ×30 + pseudoloc, gates i18n+a11y verdes |
| LT-UNLOCK-013 | Feature flags | [x] 9 flags en AppSettings default-off nullable + `UnlockFlags` resolver; independencia y round-trip testeados |
| LT-UNLOCK-014 | Permisos y confirmaciones | [x] `UnlockPermission`×8 niveles ordenados + reglas en ADR-0017 §2 |
| LT-UNLOCK-015 | Fixtures sintéticos | [x] corpus inline en `UnlockEpicTests` — procedencia documentada por fixture, PE sintético byte-a-byte, hex filler, cero material real; 23 tests |
| LT-UNLOCK-016 | Puerta de gobernanza | [x] ADR-0017 §3 — requisitos por feature, versionada, "BST lo tiene" nunca suficiente |
| LT-UNLOCK-017 | aprovechamiento funciones kernel no bloqueadas | DONE — parse tipado con valores (LuaAppliableParser), validación kernel-exacta (LuaKernelValidator, reglas verificadas en LuaConfig.cpp+Numbers.cpp), surfacing editor Builds + i18n ×30, modelo veraz-por-construcción (solo líneas que el kernel aplicará) |
| LT-DL-TOKEN-001 | depot tokens en la vía de descarga | DONE — evidencia: DepotDownloaderMod soporta -apptoken (TokenCFG → PICSRequest.AccessToken, misma inyección que Hooks_NetPacket del kernel); el fallo sin token es 'is not available from this account'/'Insufficient privileges'. Implementado retry-evidencia: primer intento anónimo exactamente igual que siempre (cero regresión), retry único con -apptoken solo cuando el propio tool reporta access-denied Y la lua instalada lleva token kernel-válido. Nativa cubierta por la cadena de fallback (null→externa). 6 tests |
| LT-DOC-001..004 | Guías usuario/arquitectura/devs/privacidad | [x] RUNBOOK/CONTRIBUTING/SECURITY/THREATMODEL/PORTABILITY + PRIVACY.md (egress real: sin telemetría remota, donación de claves opt-in, credenciales DPAPI/stdin, exclusiones de diagnóstico) + sección Documentation en README enlazándolos |

## Mods-manager — descartado

El track completo de gestor de mods (providers Workshop/Nexus/GameBanana,SteamCMD
autenticado para workshop, perfiles de instalación, load order, conflictos
cross-mod, historial de versiones con rollback, snapshots de partidas,
pre-flight de lanzamiento, import/export de listas, página Mods con tabs y
flyouts) se implementó en el árbol de trabajo y **fue eliminado completo** —
decisión de producto, no pendiente. Los tickets que lo cubrían
(LT-STEAMKIT, LT-AUTH-*, LT-LOAD-*, LT-CONFLICT-*, LT-VERSION-*, LT-PROFILE-*,
LT-MODS-*, LT-INSTALL-*, LT-SAVES-*, LT-LAUNCH-*, LT-COMPAT-*) quedan anulados;
la eliminación está registrada en CONTEXT.md §5 (~100 archivos + DI +
navegación + tests). Lo que queda del concepto "mod" en el producto actual:
`LaunchOptionEdit`/`LaunchOptionEditStore` (snapshots de launch options,
ex-`LaunchMod`/`LaunchModStore` — renombrados al retirarse el feature de mods)
y
`SaveGameManager` (backups de partidas con rotación) — features independientes
del gestor eliminado. `ModConflictScanner` (el diff de carpetas de Game Info)
también se retiró después por la misma decisión.

## Rechazado por diseño (LT-NOGO)

- DLC unlockers (CreamAPI/SmokeAPI/Koaloader) — evasión de propiedad.
- Multiplayer spoof / Spacewar — suplantación de identificadores.
- Fuentes no autorizadas — solo fuentes legítimas (manifests, packs, tools firmados).
- Logros y estadísticas — fuera del núcleo.

## Orden de ejecución adoptado

1. Fundación transaccional: LT-TEST-002 fixture → LT-ACF-001 → LT-LOCK-001 →
   LT-KEYS-003 (canarios) → LT-ACF-003.
2. Luego: LT-KEYS-002, LT-QUEUE-001.

## AT-E2E [x] — verificación AT real automatizada

- `A11y_Nvda_Speaks_App_Window_And_Toast` (`GuiE2ETests.Nvda.cs`): NVDA real
  hablando, verificado vía su propio log (`%TEMP%\nvda.log`, entradas
  `Speaking […]` — solo existen a log level IO/DEBUG; la instancia propia se
  lanza con `--log-level=10`). Attach-or-start: `LUATOOLS_NVDA` → portables en
  `%TEMP%` → instalación → nvda.exe corriendo. Sin NVDA → retorno silencioso
  (mismo gate que LUATOOLS_E2E, nunca pase falso). Verificado real: NVDA
  2024.4.2 portable habló `Gestionar` (foco nav) y `Biblioteca actualizada.
  661 juegos a bordo.` (la Notification UIA del toast, verbatim). Gotchas
  resueltos y documentados en RUNBOOK: rotación del log, foco re-driven,
  `--no-addons` inválido en portable, synth oneCore loguea sin audio
  (espeak/`silence` no).
- E2E serial: confirmado como diseño inherente (un escritorio interactivo =
  foco/ratón compartidos; paralelizar sin sesiones aisladas = falsos
  positivos). Canalización deliberada: workflow `e2e-gui` manual-dispatch
  sobre runner self-hosted `e2e` en sesión interactiva + `run-e2e.ps1` local.
  En CI default siguen gated off (`LUATOOLS_E2E=1`) — documentado, no deuda.
