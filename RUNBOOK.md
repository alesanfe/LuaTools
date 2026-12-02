# RUNBOOK — LuaTools

Procedimientos operativos para fallos comunes. Códigos de error: `AppFailure.Code`
(documentados en `Models/AppFailure.cs` y emitidos por cada servicio).

## 1. Backend de manifests caído / HTTP

**Síntoma:** los manifests no cargan; errores `http.*` o `net.*`.

1. Comprobar `AppConfig.ManifestBackendUrl` — sigue en HTTP plano
   (`http://167.235.229.108`). Es la deuda SEC-001: el servidor necesita HTTPS
   + dominio estable; el cliente ya rechaza `http://` en los flujos nuevos
   de red pero el backend legado aún depende de él.
2. Verificar espejos configurados en `AppConfig` (GitHub mirrors, Cloudflare R2).
3. Acción inmediata para usuarios: el contenido ya cacheado sigue funcionando;
   las descargas nuevas fallarán con error explícito, no con corrupción.

## 2. Fallo de verificación de payload

**Síntoma:** `verify.hash-mismatch`, `verify.no-hash`, `verify.too-large`.

- **NO** reintentar en bucle: `hash-mismatch` es permanente a propósito
  (`IsTransient=false`) — re-servir el mismo bytes no repara una manipulación.
- Comprobar que el metadato que aportó el hash procede de canal autenticado
  (los índices de update ya admiten firma Ed25519 — SEC-002).
- `verify.no-hash` ⇒ el origen no publicó hash; el proveedor debe obtenerlo de
  metadatos o el archivo se rechaza por diseño (fail-closed).

## 3. Extracción rechazada

**Síntoma:** `extract.unsafe-path`, `extract.absolute-path`,
`extract.drive-or-ads`, `extract.reserved-name`, `extract.trailing-dot-space`,
`extract.bad-chars`, `extract.duplicate-entry`, `extract.path-too-deep`,
`extract.path-too-long`, `extract.name-too-long`, `extract.too-many-entries`,
`extract.entry-too-large`, `extract.too-large`, `extract.size-mismatch`,
`extract.expansion-ratio`, `extract.nested-archive`, `extract.format-mismatch`,
`extract.unsupported-format`, `extract.corrupt`, `extract.encrypted`,
`extract.link-not-allowed`, `extract.insufficient-space`,
`extract.commit-failed`, `extract.rollback-failed`.

- Son rechazos de seguridad, no bugs del extractor. El ZIP/7z probablemente es
  malicioso o está corrupto — inspección manual fuera de la app.
- Taxonomía completa en `SafeExtractor`/`ExtractionException` (ADR-0015).
- Staging: `<destino>.staging-*` hermanos del destino + marker `.luatools-op`
  (pid+ticks); backups `<destino>.backup-*` se crean durante el commit y se
  borran solos solo si el commit tiene éxito — un `*.backup-*` que sobrevive
  contiene la única copia de archivos sobrescritos: **recuperación manual,
  nunca borrado automático**. Staging huérfano lo barre el siguiente install
  (marker de pid muerto o >24 h sin marker).
- Límites en `ExtractionPolicy` (`Default`/`UserSupplied`/`InternalPayload`) si
  un paquete legítimo grande los supera — subirlos solo dentro de los presets
  documentados en ADR-0015.

## 4. Proceso externo colgado

- Toda ejecución va por `ProcessRunner` (ARCH-004): sin shell, argumentos
  separados, timeout + kill del árbol de procesos.
- Si un hijo sobrevive a la cancelación es un bug del runner — reportar con el
  comando concreto; nunca lanzar `cmd /c` desde código nuevo.

## 5. Mirror o CDN comprometido

1. Retirar el mirror de la lista de fuentes (RES-002 — hoy son hardcoded en
   `AppConfig`, la configuración firmada es la deuda pendiente).
2. Publicar release que lo elimine; el fail-closed de `PayloadVerifier`
   (`verify.no-hash`) ya impide que un mirror sirva contenido no verificado.
3. Rotar dominio/certificado si el compromiso fue del canal, no solo del
   contenido.

## 6. Certificado TLS caducado o clave de firma comprometida

- **TLS:** el usuario no puede hacer nada — renovar en el servidor. El cliente
  rechaza certs inválidos por defecto (no hay bypass implementado ni
  planeado).
- **Clave Ed25519 (SEC-002, ya activo):** publicar índice firmado con la
  clave nueva + `keyId`; mantener la antigua válida una ventana corta según la
  rotación documentada en SEC-002. Un índice firmado con clave desconocida se
  rechaza — nunca "auto-confiar".

## 7. Actualización defectuosa

- Velopack aplica delta completo; un paquete corrupto se detecta por hash.
  SUP-001 (parcial) ya exige consenso multi-repo versión+sha256; la firma
  Authenticode del paquete (SUP-004) está lista en pipeline pero duerme
  hasta que exista certificado — ver "Activar firma de releases" abajo.
- Rollback manual: reinstalar la versión anterior desde releases; la cola y
  cachés son re-construibles.

### Activar firma de releases (SUP-004, ~15 min, solo maintainer)

El workflow `release.yml` ya contiene el job `signpath` completo y
`signing/artifact-configuration.xml` ya describe qué firmar. Solo falta la
cuenta de firma — **SignPath Foundation es gratis para OSS aprobado** y el
repo que publica releases (`alesanfe/LuaTools`, fork público):

1. Registrarse en https://signpath.io con la cuenta GitHub del maintainer y
   crear un proyecto para `alesanfe/LuaTools`.
2. En el proyecto: subir `signing/artifact-configuration.xml` como artifact
   configuration (slug `release-signing`) y crear una signing policy que lo
   referencie.
3. Generar un API token del proyecto → `gh secret set SIGNPATH_API_TOKEN`.
4. `gh variable set SIGNPATH_ORGANIZATION_ID --body "<org-id-de-signpath>"`
   y `gh variable set SIGNPATH_ENABLED --body "true"`.
5. Próximo release: el job `signpath` firma `.exe/.dll/.msi` en la nube y
   re-sube los binarios firmados. Sin pfx en nuestros secretos — la clave
   vive en HSM de SignPath.

Alternativa de pago: Azure Trusted Signing (~10 USD/mes) — mismo efecto,
otro conector de secrets; o certificado OV clásico. Mientras tanto el job
`sign` (pfx propio) sigue disponible si se prefiere autofirmar con cert de
CA propia — `scripts/make-selfsigned-cert.ps1` + `set-signing-secrets.ps1`.

## 8. Caché corrupta

- `cache.json` / índices bajo `%AppData%\LuaToolsGui\` — borrarlos fuerza
  re-descarga; ninguno contiene estado irreemplazable (los backups de fixes
  viven junto al juego, no en caché).

## 9. Índice firmado pero caducado

- `expiresAt` vencido ⇒ la actualización **no se ofrece** (fail closed — la
  firma era válida pero el índice está viejo). No hay fallback silencioso.
- Recuperación explícita: `LUATOOLS_ALLOW_EXPIRED_MANIFEST=1` en el entorno
  acepta el manifiesto caducado **solo si la firma Ed25519 sigue siendo
  válida** — la frescura es lo único que se renuncia. Uso: rotación de clave
  demorada, host de firma offline, espejo que sirve un índice viejo.
- Si el problema es la firma (clave desconocida/manipulada), ninguna variable
  de entorno la salva — eso es un incidente de seguridad (SEC-002), no un
  problema operativo.

## 10. Incompatibilidad con una actualización del cliente de Steam

- La DLL BetterSteamTools/OpenSteamTools es la superficie frágil: si Steam
  cambia interfaces, los fallos aparecen como `process.*` o ausencia de
  detección de juegos — no como corrupción (la DLL no escribe state propio).
- Mitigación: feature flags por funcionalidad nativa + matriz de
  compatibilidad (PORT-003) para saber qué versión de Steam validó cada
  release.

## CLI (CLI-002)

`LuaTools.exe <verb>` runs read-only commands WITHOUT starting the GUI (no
mutex, no WPF — output attaches to the parent terminal). `--json` for
machine-readable output. Exit codes: `0` ok · `1` error · `2` check failed ·
`3` bad arguments.

| Verb | Purpose |
|---|---|
| `status` | versions, OS/arch, Steam detection, data dir |
| `queue list` / `queue clear` | persisted in-flight queue items / drop all snapshots |
| `cache inspect` / `cache groom` | luavault size/orphan/corrupt accounting / reclaim |
| `diagnostics export <zip>` | write the support bundle |
| `config validate` | settings.json parses + is an object |
| `manifests verify` | every depotcache .manifest has the Steam magic (exit 2 on bad) |
| `manifests fetch <depot> <manifest>` | pull one manifest into depotcache via the API chain |
| `auth status` | whether stored credentials exist (never prints values) |
| `update rollback` | stage the version the last update replaced |
| `stores audit` | health-check every JSON store — Missing/Ok/Legacy/TooNew/Corrupt (exit 2 on corrupt) |
| `stores repair` | quarantine corrupt stores to `<file>.corrupt-<ts>` so they reload clean |

Mutating verbs accept `--dry-run` (prints the plan, writes nothing).
`manifests verify` on a real install caught a planted ZIP-as-.manifest
(`PK` magic) — depotcache corruption Steam would choke on; delete the
named file to clear it.

## E2E local (TEST-006)

`.\scripts\run-e2e.ps1` — builds and runs the `Category=E2E` suite: launches
the real `LuaTools.exe` in an isolated data dir and drives it through UI
Automation (pages, screenshots, a11y audit, seeded-depot retry). Needs an
interactive desktop; CI headless can't host it. `-Filter` narrows the run.
Serial by design (`[Collection(GuiSerial)]`): all tests share the one desktop —
focus, mouse and screenshots would race in parallel. For CI there's the
manual `e2e-gui` workflow, which expects a self-hosted runner labeled `e2e`
started inside an interactive session (see the workflow header).

## NVDA speech verification (TEST-006b)

`A11y_Nvda_Speaks_App_Window_And_Toast` verifies REAL spoken output, not just
the UIA contract: it reads NVDA's own log (`%TEMP%\nvda.log`) for
`Speaking […]` entries produced by focusing our nav and by the toast's UIA
Notification event. No addon needed — the Speech Viewer checklist, automated.

- Gate: same `LUATOOLS_E2E=1`. NVDA resolves via `LUATOOLS_NVDA` env →
  `%TEMP%\nvda-stable\nvda.exe` → `%TEMP%\nvda-portable\nvda.exe` →
  Program Files install → any already-running nvda.exe (attach, never kill).
- No NVDA on the host → the test returns silently (honest gate, not a fake
  pass). Provision a portable with:
  `nvda_2024.4.2.exe --create-portable-silent --portable-path=%TEMP%\nvda-stable`
- Gotchas this harness already handles: `Speaking` entries only exist at NVDA
  log level IO/DEBUG — instances the test launches get `--log-level=10` (an
  attached instance's own level applies; the assert message says so). NVDA
  rotates the log on startup — the reader resets its mark when the file
  shrinks. NVDA needs a beat after init before it processes focus — the test
  re-drives focus inside the wait window. `--no-addons` isn't accepted by
  portable builds (it pops a dialog). With no audio device, oneCore still
  *logs* speech (playback fails); espeak fails at init and `silence` never
  logs — keep the default synth.


## Activar firma Authenticode (SUP-004)

The `sign` job in `release.yml` is ready but dormant — **its exact commands
were proven locally end-to-end**: cert → `signtool sign /fd sha256 /td
sha256 /tr http://timestamp.digicert.com` → `verify /pa` → `Valid`.

1. Cert options:
   - **SignPath Foundation — free real signing for approved OSS.** This is a
     *service*, not a pfx: `release.yml` already ships a dormant `signpath`
     job + `signing/artifact-configuration.xml`. Activation (~15 min):
     1. Apply at signpath.io/foundation (public repo, OSS license). They
        issue an org-id + API token and review the project slug `LuaTools`.
     2. In their portal, register the artifact configuration from
        `signing/artifact-configuration.xml` and a `release-signing`
        signing policy bound to the GitHub integration.
     3. Repo secret `SIGNPATH_API_TOKEN`, repo vars
        `SIGNPATH_ORGANIZATION_ID` + `SIGNPATH_ENABLED=true`. Next release:
        the job zips the unsigned assets → submits → waits → re-uploads the
        signed binaries. Verify action input names against the SignPath docs
        at activation (their action evolves; the shape is in the job).
   - **Azure Trusted Signing** (~$10/mo, CA-verified org). Exposes a
     signing endpoint — keep using the existing `sign` job by exporting
     its cert, or swap the sign step for their `trusted-signing` action.
   - **Self-signed dev cert — free today:** `.\scripts\make-selfsigned-cert.ps1`
     mints `signing.pfx` + `signing.pfx.b64.txt` + `signing-public.cer`.
     Caveat: users see "unknown publisher" until they import the public
     cert (proves the pipeline; SmartScreen trust needs the CA path).
2. `base64` the pfx → repo secret `SIGNING_CERT_B64`; password →
   `SIGNING_CERT_PASSWORD`. Optional repo var `TIMESTAMP_URL` overrides
   the DigiCert default (verified reachable).
3. Set repo variable `SIGNING_ENABLED=true` — the next published release
   signs every `.exe/.msi/.dll` asset, re-uploads them signed, and only
   then `SHA256SUMS.txt` is generated (sums cover the signed bytes).
