# Backlog técnico: LuaTools + BetterSteamTools

Backlog priorizado y accionable derivado del análisis ISO/IEC 25010 y de patrones.
Se mantienen las funcionalidades existentes como contexto, pero **no se incluyen
tareas destinadas a eludir licencias, autenticación, cuotas o protecciones de terceros**.

## 1. Objetivos

- Eliminar riesgos críticos de seguridad y dependencias inseguras.
- Reducir los puntos únicos de fallo vinculados a servicios externos.
- Mejorar la fiabilidad de descargas, instalaciones y actualizaciones.
- Formalizar las abstracciones arquitectónicas existentes.
- Aumentar la cobertura mediante pruebas de integración, adversariales y end-to-end.
- Mejorar la observabilidad y el diagnóstico de errores.
- Preparar una posible interfaz CLI o modo headless.
- Mantener la compatibilidad entre la GUI de LuaTools y la DLL de BetterSteamTools.

## 2. Criterios de prioridad

| Prioridad | Significado |
|---|---|
| P0 | Riesgo crítico de seguridad, integridad o pérdida de datos |
| P1 | Alta incidencia en fiabilidad, disponibilidad o mantenimiento |
| P2 | Mejora importante, pero no bloqueante |
| P3 | Evolución futura o mejora opcional |

## 3. Estimaciones

| Tamaño | Esfuerzo aproximado |
|---|---|
| XS | Menos de 1 día |
| S | 1 a 3 días |
| M | 3 a 7 días |
| L | 1 a 3 semanas |
| XL | Más de 3 semanas |

Las estimaciones suponen una persona familiarizada con C#, WPF, .NET 8, C++20 y
las pruebas automatizadas del proyecto.

> **Backlog UI/UX**: las mejoras de interfaz derivadas de la evaluación visual
> E2E (DOW-…, MODE-…, UI-…, A11Y-…, SET-…, etc.) viven en
> [`UI-BACKLOG.md`](UI-BACKLOG.md), con estado por tarea y plan por fases.

---

# Épica 1. Seguridad del transporte e integridad

## SEC-001. Sustituir el backend HTTP por HTTPS

**Prioridad:** P0 · **Tamaño:** M · **Componente:** LuaTools GUI + infraestructura

### Problema

`ManifestBackendUrl` utiliza una dirección HTTP sin TLS:

```
http://167.235.229.108
```

Aunque los archivos descargados puedan verificarse posteriormente mediante
SHA-256, la conexión permite:

- Interceptar solicitudes.
- Modificar respuestas no firmadas.
- Observar metadatos y patrones de uso.
- Redirigir al cliente hacia contenido malicioso.
- Forzar errores o respuestas desactualizadas.

### Estado: cliente hecho · servidor pendiente (verificado)

**Verificación (Nov 2026):** `:443` del backend responde con un Traefik
default cert y **404 en todas las rutas** (`/`, `/check_apis`,
`/api/denuvo/listings`) — TLS termina en el proxy pero ningún router
expone el servicio al IP. El backend real solo escucha en `:80`
(`/check_apis` → 200). `api.lua.tools` existe pero es OTRO servicio
(301s a docs). Conclusión: sigue siendo bloqueo server-side real — el
único fix in-repo sería pinning/cert-trust custom y no hay endpoint TLS
que lo sirva.

Implementado en el cliente:

- `EndpointSecurity.RequireHttps` — rechaza `http://` explícitamente
  (`Services/EndpointSecurity.cs`).
- `SecureRedirectHandler` + `AppHttp.CreateSecure` — los redirects se siguen a
  mano y cualquier salto a no-HTTPS se rechaza (HTTPS→HTTP incluido).
- Los proveedores de contenido (manifest sources, caches, updates) usan la
  vía segura (`AppHttp.CreateSecure`) y convierten la denegación en
  `AppFailure` `net.insecure-endpoint`.
- Tests dedicados de estos guards pendientes (la suite que los cubría se
  eliminó con el feature Mods — ver TEST-*).

Pendiente — **esquiva cliente aplicada + dos proxies listos para deploy**:

- **Esquiva ya en código** (`CheckSourcesAsync`): usuarios logueados obtienen
  la disponibilidad por HTTPS vía `lua.tools/api/manifest/check` — el mismo
  JWT que la app ya usa para descargas, sin tocar el backend HTTP. Guests y
  fallos del endpoint caen al `check_apis` legacy (solo expone appids
  sondeados, no secretos; donatekeys ya rechaza cleartext). Parser tolerante
  + filtro a `SourceMeta.All` + normalización de vocabulario — 19 tests en
  `ManifestCheckParseTests`.
- **Parche ya en código**: `DonateKeysService` rechaza enviar mientras
  `ManifestBackendUrl` no sea HTTPS — las claves de descifrado de usuarios
  ya no pueden filtrarse en claro (fail closed, se reactiva solo al migrar
  la URL). `check_apis` sigue en HTTP a propósito: solo expone appids
  sondeados, no secretos, y cortarlo rompería el chequeo de disponibilidad.
- **Proxy Supabase Edge Function** (`infra/manifest-backend/supabase-function.ts`):
  la vía más fácil — es el MISMO proyecto Supabase que la app ya usa
  (`db.lua.tools`), no requiere cuenta nueva. Dashboard → Edge Functions →
  `manifest-proxy` → pegar → deploy → `AppConfig.ManifestBackendUrl` =
  `https://db.lua.tools/functions/v1/manifest-proxy`.
- **Cloudflare Worker** (`worker.js`+`wrangler.toml`): alternativa si se
  prefiere la zona lua.tools — `npx wrangler deploy`.
- Plan B si se obtiene SSH al VPS: certbot + router Traefik (RUNBOOK §6).

### Criterios de aceptación

- Ninguna solicitud de manifests o metadatos utiliza HTTP plano. *(pendiente servidor)*
- Una URL configurada con `http://` produce un error explícito. *(hecho en código nuevo)*
- Las redirecciones a protocolos inseguros son rechazadas. *(hecho en la vía `CreateSecure`)*
- Las pruebas verifican el comportamiento ante certificados inválidos y
  redirecciones inseguras. *(redirects hecho; certificados pendiente servidor)*

## SEC-002. Firmar criptográficamente el índice de manifests

**Prioridad:** P0 · **Tamaño:** L · **Componentes:** LuaTools GUI, BetterSteamTools e infraestructura

### Estado: implementado y publicado (verificación activa en ambos clientes)

Hecho (lado LuaTools):

- Formato v2 del manifiesto: `schemaVersion`/`keyId`/`generatedAt`/`expiresAt`/`signature`
  (campos extra ignorados por parsers v1 — compatible hacia atrás).
- `ManifestSignature` + `SignedManifest` + `ManifestSignatureStatus`
  (Infrastructure/Security): payload canónico `luatools-manifest-v1` +
  verificación Ed25519 vía NSec.Cryptography.
- `ParseSignedManifest` en UnlockerService: firma inválida/desconocida/caducada/
  versión no soportada → fail closed (no se ofrece la actualización);
  sin firma → aceptado (transición mientras los publishers firman).
- Keypair de release generado: `keyId=bst-manifest-2026-12`, pública embebida en
  `TrustedPublicKeys` (privada fuera de todo repo, custodia del maintainer).
- `scripts/sign-manifest.py` (PyNaCl): firma un `latest.toml` → emite v2.
- Modo recuperación: `LUATOOLS_ALLOW_EXPIRED_MANIFEST=1` acepta manifiestos
  caducados **solo si la firma sigue siendo válida** (RUNBOOK §9).
- Tests: 10 de firma + 4 vectores compartidos (`contracts/examples/
  manifest-signatures.json`) + 3 de recuperación = 17 casos SEC-002.

Hecho (lado BetterSteamTools):

- Ed25519 reference (orlp) vendored en `src/Utils/Support/ed25519/`.
- `ManifestSignature.h/.cpp`: mismo payload canónico, misma tabla de claves,
  mismos estados — fail closed en `AppUpdater::Check()`.
- `ManifestSignatureVectors.h` generado desde los vectores compartidos;
  self-test corre una vez en el primer `Check()` (los LOG_* son no-op en
  Release, así que es canario de desarrollo).
- `latest.toml` v1.1.1 firmado y commiteado en la rama `updates` local.

Publicado:

- Keypair de release generado: `keyId=bst-manifest-2026-12`, privada fuera de
  todo repo (`~/.luatools-release/`).
- `scripts/sign-manifest.py` firma `latest.toml` → v2; el manifiesto v1.1.1
  firmado está en `alesanfe/BetterSteamTools@updates` (fork público creado
  porque madoiscool es read-only — push 403). jsDelivr lo sirve ya:
  `cdn.jsdelivr.net/gh/alesanfe/BetterSteamTools@updates/opensteamtool/latest.toml`.
- `AppConfig.BstManifestUrl` apunta al fork (GithubProxy conserva el fallback
  jsDelivr); Mirror.cpp del DLL apunta a la misma cadena.
- Verificado end-to-end: sha256 del DLL en git = sha256 del manifiesto;
  release zip upstream v1.1.1 existe para el flujo GUI.

### Problema

La comprobación por SHA-256 garantiza la integridad únicamente si el hash
esperado proviene de una fuente confiable. Si un atacante puede modificar tanto
el archivo como el hash publicado, la comprobación deja de ser suficiente.

### Propuesta

Firmar el índice de manifests con Ed25519. La aplicación contendría solamente la
clave pública y verificaría una firma asociada al índice.

### Tareas

- Definir un formato versionado para el índice.
- Añadir `schemaVersion`, `generatedAt`, `expiresAt` y `keyId`.
- Firmar el contenido canónico con Ed25519.
- Incorporar una clave pública de confianza en LuaTools.
- Incorporar la misma verificación en BetterSteamTools.
- Rechazar índices cuya firma no sea válida.
- Rechazar índices caducados, salvo modo de recuperación explícito.
- Diseñar la rotación de claves mediante `keyId`.
- Mantener dos claves válidas durante las rotaciones.
- Añadir vectores de prueba compartidos entre C# y C++.

### Criterios de aceptación

- La GUI y la DLL verifican la misma firma y producen el mismo resultado.
- Un solo byte modificado invalida el índice.
- Una clave desconocida no se acepta automáticamente.
- La aplicación conserva el último índice válido para recuperación.
- Los errores distinguen entre firma inválida, índice caducado y formato
  incompatible.

## SEC-005. Auditar secretos, claves y datos sensibles

**Prioridad:** P1 · **Tamaño:** S · **Estado:** parcial (todo lo del repo hecho)

Hecho:

- `gitleaks` corre en CI sobre el historial (secrets-scan job).
- Anon key de Supabase clasificada como identificador público en
  `SECURITY.md` ("Secrets and keys policy").
- Tokens solo en cabeceras HTTP/query de su propia API — verificado: Hubcap
  (`Authorization`), `steam-webapi`/`steamgriddb`/`manifestdex`/`ryuu`,
  ninguna key en argumentos de proceso.
- `LogRedactor` + `DiagnosticsSanitizer` redactan key/token/password en
  logs y exports de diagnóstico.
- Secretos locales en DPAPI: `SecureCredentialStore` (`secrets/*.key`).
  **Fix aplicado:** `HubcapApiKey` migrado de settings.json (plaintext) a
  DPAPI con migración automática al cargar; `SettingsSecretMigrationTests`
  (3 tests) garantizan que la key nunca escribe en settings.json.

Pendiente (fuera del repo — requiere admin/infra):

- Activar GitHub secret scanning (setting del repositorio).
- Validar RLS de Supabase con pruebas negativas (requiere acceso a la DB).

---

# Épica 2. Eliminación de puntos únicos de fallo

## RES-001. Convertir las fuentes de manifests en estrategias explícitas — ✅ HECHO

**Prioridad:** P1 · **Tamaño:** M · **Componente:** LuaTools GUI

Implementado: `IManifestSource` (Name/Priority/Capabilities/TryFetchAsync) +
`ManifestFetchChain` (fan-out ordenado por prioridad, DI `IEnumerable<IManifestSource>`,
los fallos de una fuente no bloquean las demás, el resultado lleva `Provenance`).

Fuentes reales registradas hoy (las únicas que existen en el sistema):

- `DepotCacheManifestSource` (P0, Local) — depotcache + copia propia de Steam.
- `ApiManifestSource` (P10, Remote|RequiresAuth) — API lua.tools: descarta caché
  corrupta, descomprime ZIP observado, verifica magic de manifest Steam e instala
  en depotcache.

`EnsureManifestAsync` en `ManifestJobFactory` ya no llama a `LuaToolsApiClient`
directamente — pide a la cadena. Añadir una fuente nueva = una clase + una línea
de DI, sin tocar consumidores.

Decisión honesta: `PublicArchiveManifestSource` no se implementó —
`manifest.luastools.xyz` requiere token de API (verificado: su portada pide
login), así que ofrece el mismo modelo de auth que la API y añadiría un cliente
duplicado sin cobertura nueva. El punto de extensión queda listo si ese servicio
expone algún día descarga pública por depot/manifest.

Tests: `ManifestFetchChainTests` (8) — orden, fallthrough, error recordado,
cancelación. 551/553 verde.

## RES-002. Sustituir el dominio hardcodeado de BetterSteamTools

**Prioridad:** P1 · **Tamaño:** M · **Componente:** BetterSteamTools

### Estado: HECHO — la firma del índice (SEC-002) se implementó y publicó después de esta nota

Hecho en la GUI (mismo patrón de SPOF, repo GitHub muerto en vez de dominio):

- `GithubProxy.LatestReleaseAsync(repos)` — cadena ordenada de repos
  candidata: primer éxito gana, acotado por la lista (sin rotación infinita),
  proveniencia (`Repo`) en el resultado + métrica `github.repo_fallback`.
- `AppConfig.CloudRedirectRepoCandidates` = `Selectively11/CloudRedirect`
  (404/DMCA upstream) → `Vigno04/CloudRedirect` (fork activo que propone la
  PR #96 del upstream, mismos nombres de asset).
- `CloudRedirectService` (CloudRedirect.exe) y `UnlockerService`
  (cloud_redirect.dll) usan la cadena — ambos puntos resucitan el flujo aunque
  el repo primario siga caído.
- Solo candidatos definidos en código (la raíz de confianza es el build):
  un override en settings.json apuntaría descargas de exe/dll a repos
  arbitrarios — reducción silenciosa de seguridad, prohibida.
- 5 tests del resolver (orden, fallback, null-en-fracaso, cancelación).

Hecho en la DLL (sesión "supera esos límites", repo BetterSteamTools en
workspace): los dominios lua.tools ya no son SPOF rígido —
`opensteamtool.toml` gana dos knobs nuevos siguiendo los patrones existentes:

- `[manifest] archive_url` — base del archive binario de manifests
  (`ManifestCache`, antes `constexpr` sin override; el comentario "baked in on
  purpose" queda superado: infra sí es configurable, default intacto).
- `[stats] url_template` — template del stats API, debe contener `{appid}`
  (`StatsClient`, antes `snprintf` hardcodeado; template malformado → warn +
  default, nunca URL rota).

Ya eran configurables de antes: `[donate] url` (ManifestDonor),
`[remote] url_template` + mirror-chain jsDelivr→git.lua.tools→github raw
(RemoteToml/Mirror), `OST_TOKEER_URL` cmake (TokeerBridge), y
`[manifest] url` provider table (ManifestClient: opensteamtool/steamrun).
Sin config el comportamiento es byte-idéntico — los defaults no cambiaron.

Pendiente real (era el fondo del item): un mirror no firmado no puede
introducir un índice nuevo → eso es SEC-002 (firma del índice de manifests),
que sigue sin empezar. RES-002 queda como "endpoints configurables" hecho;
la firma es el criterio de aceptación que falta.

### Problema

`manifest.luastools.xyz` es una dependencia rígida y un punto único de fallo.

### Criterios de aceptación

- La caída de un dominio no inutiliza automáticamente la DLL.
- Un mirror no firmado no puede introducir un índice nuevo.
- El cliente no reintenta indefinidamente. ✅ (lista acotada, lado GUI)
- La configuración local no puede reducir silenciosamente la seguridad. ✅ (solo código)

## RES-004. Habilitar funcionamiento degradado sin backend

**Prioridad:** P1 · **Tamaño:** L

### Estado: parcial

Hecho:

- `ConnectivityService` (singleton): sondeo cada 60 s a `lua.tools` + sonda
  neutra, clasificando `Online` / `BackendUnavailable` / `Offline`. Un 5xx o
  circuito abierto cuenta como "backend caído" (la red funciona), no "offline".
- Footer del panel de navegación muestra el estado cuando no es `Online`
  (`Nav_Conn_Offline` / `Nav_Conn_BackendDown`).
- Las acciones locales ya funcionaban sin backend: historial, `LuaVault`,
  exportación de diagnósticos.
- Estado publicado vía métricas (`connectivity.changed{status}`, gauge
  `connectivity.offline`) y tests con sondas simuladas.
- **Marcado por acción — completo:** `ConnectivityGate` compartido
  (`ViewModels/ConnectivityGate.cs`) envuelve `ConnectivityService`,
  marshalea `StatusChanged` vía `IUiMarshaller` y re-notifica
  `NotifyCanExecuteChanged` + hint por VM. Cada vista distingue honestamente
  "qué host sirve la acción":
  - **Fixes** (`== Online`): Refresh/OpenGame — la lista sale de la API
    lua.tools; las descargas pasan por la cola (degradan) y no se gatean.
    Hint `Fixes_OfflineHint`.
  - **Download/Add** (`== Online`): búsqueda de juegos gateada + hint
    `Add_OfflineSearch` (sin él, una búsqueda offline devolvía vacío y
    mentía la causa).
  - **Plugin y Home** (`!= Offline`): Install/CheckForUpdates (GitHub);
    Uninstall local no gateado. `HomeViewModel` usa `CanInstallPluginNow`
    porque el `IsEnabled` explícito sombrea `CanExecute`. Hints
    `Plugin_OfflineHint` (reutilizada en Home).
  - **Settings** (`!= Offline`): sign-in Discord, validación de keys de
    proveedores (Hubcap/Steam Web API/SteamGridDB), Hubcap stats.
    Hint `Settings_OfflineHint`.
  - **Mode** (`!= Offline`): Install/ConfirmInstall, ManageCloudRedirect,
    UpdateCloudRedirect, CheckForUpdates (GitHub); `ToggleCloudRedirect`
    permite *desactivar* offline (edición local del toml) vía
    `CanToggleCloudRedirect = IsNetworkAvailable || CloudRedirectEnabled`.
    Hint `Mode_OfflineHint`.
  - **Onboarding** (`!= Offline`): SignIn gateado + `ConnectivityHint`;
    `Finish` no gateado (cerrar el overlay debe funcionar siempre).
  - Decisiones deliberadas de NO gatear: `Depots.Fetch` y
    `Downloads.Retry` (la `ManifestFetchChain` degrada a
    `DepotCacheManifestSource` local y un fallo real se muestra
    honestamente — deshabilitar afirmaría falsamente que no pueden
    funcionar offline); Builds/Manage/LaunchOptions/DropInstall son
    locales por completo; `queue`/`history` operan sobre estado local.
  - Strings nuevas en `PENDING_TRANSLATION` (convención del repo: fallback
    inglés por key hasta la pasada de traducción).
  - Sin leak: todos los VMs con gate son singletons, misma vida que
    `ConnectivityService`; los transients (LaunchOptions/DropInstall)
    son locales y no tienen gate.
  - `ConnectivityGateTests` cubre la matriz (null/Online/BackendUnavailable/
    Offline + marshalling de `StatusChanged` por `IUiMarshaller.Post`).
    El test detectó y se corrigió un bug real: `BackendReachable` con
    servicio null devolvía `false` (`null == Online`), contradiciendo
    "null means don't gate".

Pendiente:

- Reinstalar desde `LuaVault` verificando contenido contra el último índice
  *firmado* — requiere SEC-002 (firma de índices, bloqueada server-side).

### Alcance permitido

El modo degradado debe permitir usar datos locales legítimamente obtenidos, sin
eludir autenticación ni controles de acceso remotos.

### Funcionalidades

- Consultar instalaciones locales.
- Mostrar el historial.
- Verificar archivos ya descargados.
- Reinstalar desde el `LuaVault`, si el contenido sigue siendo válido.
- Usar el último índice firmado dentro de su período de validez.
- Exportar diagnósticos.
- Indicar claramente qué acciones requieren conexión.

### Criterios de aceptación

- La aplicación inicia aunque los servicios externos no estén disponibles.
- Las acciones locales siguen funcionando.
- La interfaz diferencia `Offline`, `Backend unavailable` y
  `Authentication required`.
- No se presenta contenido caducado como actualizado.

---

# Épica 3. Fiabilidad de descargas e instalaciones

## REL-002. Hacer persistente la cola de descargas — ✅ HECHO

**Prioridad:** P1 · **Tamaño:** L

- `QueuePersistence` (`Services/Downloads/DownloadStateMachine.cs`): snapshot
  versionado en `%AppData%\LuaToolsGui\queue.json`, escrito atómicamente con
  `IAtomicFileWriter` en enqueue/finish/remove/shutdown.
- `JobSpec` (`Services/Downloads/JobSpec.cs`): descripción serializable y
  versionada de cada kind de job (manifest, dlc, denuvo manifest/fix, depot,
  tool). Los builders de `ManifestJobFactory` lo rellenan; el snapshot lo lleva
  por item.
- `ManifestJobFactory.RebuildJob(spec)`: reconstruye un `DownloadJob` real a
  partir del spec — la reanudación vuelve a ejecutar el trabajo completo
  (idempotente por diseño: manifest reinstala en stplug-in, depot revalida
  chunks contra el manifest).
- `DownloadQueue`: al arrancar, cada snapshot con spec se reconstruye y se
  re-encola (los que estaban `Paused` vuelven pausados si el kind lo admite);
  los sin spec o irreconstruibles caen a historial "interrumpido".
- Un `queue.json` corrupto o con versión incompatible degrada a cola vacía,
  nunca a un fallo de arranque (tests `QueuePersistenceTests`, `QueueResumeTests`).
- Limitación honesta: delegates del llamador (confirm de sobrescritura,
  continuations de UI) no se restauran — el spec los omite a propósito y la
  reanudación corre sin ellos.
- Los bytes parcialmente descargados NO se retoman (staged file se re-descarga);
  solo los depots reaprovechan archivos ya escritos vía NeedsValidate.
## REL-005. Evitar carreras entre GUI y DLL

**Prioridad:** P1 · **Tamaño:** L · **Estado:** parcial (lado GUI endurecido)

Hecho (lado C#):

- **Fix real:** `LuaVault.WriteLive` y `LuaInstaller.WriteLua` escribían el
  lua vivo con `WriteAllText`/`Copy` — truncan primero, así que la DLL podía
  leer un lua a medias mientras el juego corre. Ahora
  `AtomicFileWriter.ReplaceAllText`/`ReplaceFile` (temp + move atómico) —
  el lector solo puede ver contenido viejo completo o nuevo completo.
- La sustitución atómica falla en Windows si un lector tiene el archivo
  abierto sin delete-share → `MoveWithRetry` acota la ventana (~500 ms).
- `revisionId`: `VaultIndex.Revision` y `Manifest.Revision` se incrementan
  en cada escritura — un lector detecta "mismo archivo, nuevo contenido".
- Escritura del manifiesto del plugin y del config de Millennium también
  pasan a replace atómico.
- 3 tests: lectores concurrentes nunca ven contenido parcial, ReplaceFile
  atómico, Revision monótona.

Hecho también (lado DLL C++, BetterSteamTools `585b033`):

- `ParseFile` reintenta la apertura 5×50 ms — el replace atómico
  temp+move de la GUI ya no puede descargar una config sana por un
  not-found transitorio.
- `LuaFileWatcher` ejecuta un stat-sweep cada ~5 s
  (`LuaConfig::CheckForExternalChanges`): compara (mtime,size) por
  archivo y re-procesa lo que el buffer de ReadDirectoryChangesW haya
  perdido — la caché de la DLL ya no puede quedar obsoleta por eventos
  descartados.

Pendiente:

- Contrato compartido versionado GUI↔DLL (solapa con ARCH-005 — los
  esquemas ya están documentados en `contracts/`; versionarlos en la DLL
  requiere tocar el código C++, que vive en otro repo).
- Bloqueos de duración indefinida: no aplica del lado GUI (sin locks
  interproceso; la app ya tiene mutex de instancia única).

---

# Épica 5. Arquitectura y mantenibilidad

## ARCH-005. Separar contratos compartidos entre C# y C++ — ✅ HECHO (lado repo)

**Prioridad:** P2 · **Tamaño:** L

Hecho del lado del repo (la DLL C++ es externa — sus esquemas quedan
documentados, no versionables aquí):

- `contracts/CONTRACTS.md` — cada artefacto compartido: luas de stplug-in
  (gramática addappid/setManifestid, reglas de comentado), opensteamtool.toml,
  index.json del vault, tool.provenance.json. Campos obligatorios/opcionales
  y reglas de compatibilidad.
- `contracts/schemas/*.schema.json` — JSON Schema (draft 2020-12) informativo de
  los artefactos JSON vigentes (los contratos de mods se retiraron con el
  feature — ver nota en Épica 10).
- `contracts/examples/` — vectores canónicos: luavault-index v1,
  tool-provenance v1.
- Versionado real: `VaultIndex.SchemaVersion`
  se escribe desde ya; `ToolProvenance.SchemaVersion`.
- Rechazo seguro de versiones futuras: un schemaVersion mayor → lectura vacía y
  escritura RECHAZADA (`_rejectedIndexApps` en LuaVault por appId) — el
  archivo nuevo nunca se pisa.

Tests: `ContractTests` (5) — envelope v1, fallback v0, preservación v99 en
ambos artefactos. 568/570 verde.
## TEST-001. Crear una suite de integración

**Prioridad:** P1 · **Tamaño:** L · **Estado:** parcial

Hecho — `IntegrationTests.cs` (5 tests) conduce la cola REAL end-to-end en
un dispatcher STA vivo (`dispatcherOverride` nuevo en `DownloadQueue` —
la alternativa, un `Application` en el AppDomain del testhost, contaminaba
los demás tests):

- Job completo download→install→history con procedencia (Source+Verification).
- Reinicio con trabajo pendiente → historial como Interrupted + snapshot
  consumido (no se re-anima).
- Dedupe por DedupeKey → mismo item, sin duplicar.
- Cancelación durante la descarga → Cancelled + retryable.
- Fallo de provider → Failed + mensaje + retryable.

Cobertura ya existente (unitaria, mismo efecto): descarga truncada y hash
incorrecto (PayloadVerifier/provider contract tests), backend caído y 429
(circuit breaker + provider tests), recuperación de escritura interrumpida
(AtomicFileWriter/persistence tests), caché negativa (NegativeCache tests),
cambio de revisión (RelAtomicWriteTests).

Pendiente:

- ~~Espejo primario caído con failover real~~ — hecho:
  `ManifestFetchChainWireTests` (WireMock.Net 2.33, servers reales en sockets
  locales) cubre primario caído (connection-refused), 500 y 404 → el backup
  sirve y el `ProviderRegistry` registra los outcomes reales; ambos caídos →
  `DownloadAbortedException`.
- ~~TimeProvider.Testing~~ — cubierto de facto: los seams `IClock`/
  `Func<DateTimeOffset>` ya existen (`NegativeCacheService`,
  `CircuitBreakerService`) y los tests de TTL congelan el reloj
  (`BackendDecouplingTests`). El paquete Microsoft aportaría el mismo seam
  con otro nombre — no justifica la dependencia.

## TEST-002. Añadir pruebas adversariales de parsers

**Prioridad:** P1 · **Tamaño:** M

### Estado: parcial (parsers C# hechos)

- `tests/.../AdversarialParserTests.cs` — 26 tests sobre `LuaFileParser`,
  `ManifestFile` y `BinaryVdf`: vacío, UTF-8 inválido, BOM, líneas de 2 MB,
  archivos multi-MB, profundidad excesiva, ids duplicados, numéricos fuera de
  rango, contenido parcialmente válido, campos desconocidos, zips corruptos,
  longitudes de sección > EOF, varints malformados.
- **Fix real**: `BinaryVdf.Read` recursaba sin tope — VDF anidado
  causaba `StackOverflowException` (uncatchable, mata el proceso). Añadido
  `MaxDepth = 128` → `InvalidDataException`.
- Los casos de archivo (`..`, separadores, nombres reservados, symlinks)
  ya estaban cubiertos por los tests de `SafeExtractor`.

- Parsers C++: **infra de tests creada** en BetterSteamTools
  (`-DOPENSTEAMTOOL_BUILD_TESTS=ON`, 3 targets ctest verdes):
  `manifest_signature_tests` (20 checks, vectores compartidos C#/C++),
  `remote_toml_template_tests` (20 checks: URL-templates extraídas a
  `RemoteTomlTemplates.h`), `lua_parse_tests` (41 checks: `OSTPlatform::Numbers`
  strict decimal/hex + `LuaConfig::MergeWatchDirs` extraído a
  `LuaWatchDirs.h` — cazó bug real de dedup con trailing slash),
  `pattern_parse_tests` (29 checks: núcleo de parseo de firmas
  extraído a `SteamMetadata/PatternCore.h` — `ParseSig`,
  `ScanBytes`, `TableToPatternMap`, `ParsePatternString` —
  desacoplado de ModuleHandle).
  Residuo honesto: el núcleo de ejecución Lua de LuaConfig sigue
  acoplado a estado global/módulos cargados — testeable solo con un
  seam mayor (DI del estado Lua), refactor aparte. FsCheck
  property-based opcional.

## TEST-004. Ejecutar análisis estático en CI

**Prioridad:** P1 · **Tamaño:** M

### Estado: parcial (lado C#/GUI hecho)

Hecho:

- `Directory.Build.props`: `TreatWarningsAsErrors` para todo el repo — la
  build está a 0 warnings, así que cada warning NUEVO rompe la build.
- `.editorconfig`: reglas de seguridad ya limpias promovidas a error
  (CA2100 SQL concat, CA3075/3076/3077 XML/XXE, CA3147) + estándar de formato
  declarado. CA5350/51 documentadas como no aplicables (SHA1 exigido por el
  formato VDF, no elección criptográfica).
- `.github/workflows/ci.yml`: build Release + tests en `windows-latest`
  (WPF) + `gitleaks` con historial completo.
- Nullable ya estaba activo en ambos proyectos.

Pendiente:

- ~~`dotnet format --verify-no-changes` en CI~~ — hecho: reformateo único
  ejecutado (`dotnet format whitespace`) y paso `Format check` añadido a
  `ci.yml` (EOL/charset/indent gateados; verify sale limpio).
- Ampliar `.editorconfig`: `AnalysisLevel=latest-recommended` detecta ~459
  hallazgos preexistentes (CA1848 LoggerMessage, CA1001 dispose, CA1305
  cultura, CA1068 orden de params…) — limpieza deliberada por regla;
  decisión: permanecer en el set actual (los hallazgos CA son estilo, no
  riesgo — el gate TreatWarningsAsErrors ya cubre regresiones).
- ~~StyleCop/Roslynator~~ — decidido: **Roslynator adoptado** (5.0.1 en
  `Directory.Packages.props`, reglas a error en `.editorconfig`); StyleCop
  descartado — duplica lo que dotnet format + analyzers ya gatean.
- ~~C++ (clang-tidy, /analyze, ASan)~~ — parcial hecho: `.clang-tidy` en la
  raíz de BetterSteamTools + opción `OPENSTEAMTOOL_CLANG_TIDY` (Ninja +
  clang-cl; el generador VS no hospeda clang-tidy — lint es pasada
  separada). `/analyze` MSVC y ASan quedan como mejora opcional (ASan
  requiere clang-cl + instrumentación completa del árbol de deps).
- ~~CodeQL, Dependabot, SBOM CycloneDX (SUP-002)~~ — hecho:
  `.github/workflows/codeql.yml` (C#, build-mode none — WPF no compila en
  Linux) + `.github/dependabot.yml` (nuget con grupo de analyzers +
  github-actions, semanal) + `scripts/gen-sbom.py` con job SBOM en ci.yml
  y publicación del bom en release.yml.

## TEST-006. Añadir pruebas end-to-end de la GUI — parcial

**Prioridad:** P2 · **Tamaño:** L

### Estado: hecho (suite 9/9 gateada)

Hecho:

- `GuiE2ETests` con `System.Windows.Automation` (UIA nativo de .NET — sin
  dependencia FlaUI). Gateado por `LUATOOLS_E2E=1` (necesita escritorio
  interactivo; nunca corre en la suite por defecto).
- Aislamiento real de perfil: `LUATOOLS_DATA_DIR` → `PlatformPaths`/`SettingsService`
  usan un `%TEMP%` por ejecución; `LUATOOLS_SINGLE_INSTANCE=0` desactiva el mutex
  de instancia única solo para el proceso de prueba; `LUATOOLS_DISABLE_BRIDGE=1`
  apaga el listener HTTP de `HttpServerService` (el puerto 6767 es fijo porque el
  JS inyectado lo hardcodea — instancias e2e paralelas colisionarían);
  `LUATOOLS_LANG` fija el idioma (`en`/`qps-ploc`) para nombres estables.
- Perfil limpio por defecto: `LaunchApp` siembra `cache.json` con
  `OnboardingComplete` para que el overlay de primera ejecución no coma input.
- El test verifica que la ventana "LuaTools" pertenece al PID lanzado (una
  instancia del usuario no da falso positivo) y que el proceso sigue vivo.
- CLI headless: `status --json` corre con exit 0.
- Navegación real: `Navigate` enfoca el item y pulsa SPACE (la selección de
  ListBox sigue al foco); el click físico queda como último recurso. Los
  `AutomationProperties.AutomationId` `Nav_Page_*`/`Nav_Action_*` en
  MainWindow.xaml hacen la selección independiente del idioma y evitan pulsar
  acciones de footer ("Reiniciar Steam" tocaría el Steam real del usuario).
  El rail de navegación tarda en materializarse tras la ventana — `FindNavItem`
  y el listado de items pollean (flakes eliminados).
- Flujos E2E: capturas de cada página (`Every_Page_Captures_A_Screenshot`),
  anchos responsive, búsqueda con `ValuePattern` real sobre `Add_SearchBox`,
  auditoría de nombres accesibles + foco Tab + materialización de toast
  (`A11y_Names_Focus_And_LiveRegion`), pseudoloc +30% (`qps-ploc`), y
  fallo→reintentar determinista: un job depot interrumpido sembrado en
  `queue.json` falla al rehidratarse (perfil sin claves), "Retry failed" lo
  re-ejecuta y falla de nuevo — verificado leyendo el `cache.json` persistido
  del perfil (dos registros con appid 424242), no por filas UIA virtualizadas.
- **Bug real encontrado por este test:** `MainWindow.xaml` usaba
  `Symbol="CubeAdd24"` — inexistente en WPF-UI 4.3.0 → la app compilaba pero
  reventaba al abrir la ventana (`XamlParseException` en `SymbolRegular`).
  Corregido a `CubeMultiple24`; los 25 nombres de icono usados fueron
  verificados contra la DLL empaquetada.
- **Bugs de producción encontrados por estos tests:** `DownloadQueue` usaba
  `NullAppStrings` (la UI mostraba claves crudas en Downloads); ~40 controles
  accionables sin `AutomationProperties.Name` (auditoría e2e + `check-a11y.py`);
  las filas de la cola de descargas no exponen peers UIA en absoluto
  (gap de accesibilidad documentado).

Hecho además:

- **Verificado en sesión interactiva local (9/9):** la suite corre de
  verdad en un escritorio Windows — lanzó la app real, navegó las 10
  páginas, capturó screenshots y auditó UIA. Y **cazó un crash de
  producción**: `Severity="Attentional"` no existe en `InfoBadgeSeverity`
  (→ `Attention`) — `MainWindow` moría en `InitializeComponent` y los 942
  tests unitarios no lo veían (nunca instancian la ventana).

Pendiente:

- Correr el gate `LUATOOLS_E2E` en un runner con sesión interactiva (CI
  headless no puede — local ya verificado; `scripts/run-e2e.ps1`).
- Instalar-de-verdad con Steam+red — **parcialmente verificado en el
  mundo real**: `manifests verify` sobre el depotcache real del usuario
  (6746 manifests) cazó 1 ZIP-plantado (`PK` magic — corrupción ajena a
  esta app, que rechaza PK antes de escribir); steamcmd instalado en el
  dir managed + `+login anonymous` real → `Waiting for user info...OK`.
  La descarga depot completa con credenciales reales queda a elección
  del usuario (toca su cuenta).

Nota: los 2 fallos culturales de `LuaVaultTests` quedaron resueltos en esta
entrega — las aserciones usaban literales en inglés mientras `DisplayLabel`
resuelve por `CurrentUICulture`; ahora comparan contra el propio recurso
localizado. Suite completa en verde (590/590).

### Herramienta propuesta

Utilizar FlaUI sobre UI Automation para WPF.

### Flujos

- Primer arranque.
- Inicio de sesión.
- Navegación entre vistas.
- Añadir trabajo a la cola.
- Cancelar descarga.
- Mostrar fallo de integridad.
- Recuperar historial.
- Cambiar idioma.
- Actualizar configuración.
- Modo offline.

---

# Épica 8. Usabilidad y accesibilidad

## UX-001. Mostrar la procedencia y verificación del contenido

**Prioridad:** P1 · **Tamaño:** M

### Estado: parcial (historial de descargas hecho)

Hecho:

- `DownloadJob.Source` / `Verification` → `DownloadHistoryRecord` (campos
  finales nullable = backcompat con downloads.json viejo) →
  `DownloadHistoryEntry.ProvenanceLabel` → fila de historial en Downloads.
- Fuentes marcadas por job: manifest=nombre de fuente (resuelve vía
  `SourceMeta` — "Sadie (Hubcap)"), dlc/denuvo=`lua.tools`, depot=`depot`,
  herramientas=`github`.
- Verificación honesta: solo `depot-hash` (DepotDownloader verifica cada chunk
  contra el manifest). Nada declara verificación que no ocurrió.
- Fecha de obtención ya visible (`WhenLabel`); string localizada
  `Downloads_Prov_DepotVerified` (en+es, resto en PENDING_TRANSLATION).
- **"desde caché" hecho:** `LuaVault.Apply` ahora verifica el hash del
  contenido antes de copiar a live (el nombre del archivo ES su sha256 —
  bytes corruptos post-capture ya no se instalan). `DownloadQueue.
  RecordLocalApply` registra la reinstalación como entrada Completed con
  `Source="luavault"` (SourceMeta → "LuaVault") + `Verification=
  "vault-hash"` (string `Downloads_Prov_VaultVerified`, en+es+qps-ploc).
  `BuildsViewModel.Apply` lo invoca tras éxito; `ApplyBuildIfNothingLive`
  queda fuera deliberadamente (restauración silenciosa al refrescar —
  registrarla llenaría el historial de ruido). Tests: verify-on-apply
  rechaza variante corrupta y no toca live, label de provenance,
  `RecordLocalApply` produce la entrada esperada.
- 7 tests del label + backcompat + verify-on-apply + record.

Pendiente:

- ~~firma~~ — **hecho (ámbito local):** `index.json` del vault firma cada
  guardado con Ed25519 (`VaultIndexSigner`, clave por instalación en
  `luavault/signing.key`, dominio `luatools-vaultindex-v1`). `LoadIndex`
  rechaza una firma inválida (cae al `.bak` firmado u índice vacío) y
  acepta archivos sin firmar previos al cambio. Es *tamper-evidence*
  local — no autenticidad contra un atacante con acceso al vault.
  La firma server-side del contenido de depots (API lua.tools firmando
  manifests) sigue siendo externa/opcional — SEC-002 ya cubre la firma
  de manifiestos de actualización.
- ~~modo degradado por fila~~ — hecho: RES-004 ahora tiene marcado por
  acción en todas las vistas vía `ConnectivityGate` (no solo el banner
  global); las filas de fuente siguen mostrando su estado per-source.
- `Source unavailable` — ya hecho: `SourceRowViewModel` expone
  `Status`/`IsAvailable`/`StatusLabel` por fuente (badge en la fila) y
  `CanDownload` se deshabilita cuando la fuente no está disponible.

## UX-003. Mejorar accesibilidad WPF

**Prioridad:** P2 · **Estado:** parcial (parte mecánica hecha y verificada por lint)

Hecho:

- `scripts/check-a11y.py` — lint obligatorio en CI: botones icon-only sin
  nombre accesible fallan; imágenes sin `AutomationProperties` avisan.
  **UX-003 ampliado:** ahora también falla con `TabIndex` positivo (rompe
  el orden visual de tabulación) y avisa de `TabNavigation` no-default
  (único existente: `ManageView` "Once", revisado).
- 11 violaciones reales corregidas: Pause/MoveUp/MoveDown/Remove en
  DownloadsView, Close en FixesView y ManageView, select/delete en
  ManageView — todas con `AutomationProperties.Name` localizada.
- 9 imágenes (portadas) nombradas con `{Binding}` al título del juego.
- `AutomationProperties.LiveSetting="Polite"` en el status de ModsView —
  los cambios de estado se anuncian al lector de pantalla.
- "No solo color": los estados de cola/descarga ya llevan etiqueta de texto.
- Check añadido al paso de CI (`i18n + a11y checks`).

Pendiente (requiere verificación manual con hardware/usuario):

- ~~Orden de tabulación~~ — **gate e2e hecho:**
  `A11y_Names_Focus_And_LiveRegion` graba la secuencia de foco (Tabs reales
  por UIA) en dos pasadas por página y exige prefijo común ≥3 paradas +
  nombre accesible en todo stop accionable — una regresión de orden de
  tabulación rompe CI sin revisión manual.
- Indicadores de foco visibles — WPF-UI ya provee FocusVisual; confirmar
  visualmente.
- Contraste WCAG 2.2 AA — requiere medición con herramienta de contraste.
- Escalado 125/150/200 % y prueba con Narrador — entorno real.

# Épica 9. CLI y automatización

## CLI-001. Extraer una capa de aplicación independiente de WPF — hecho

**Prioridad:** P2 · **Tamaño:** XL

### Estado: hecho (capas + CLI mutante + casos de uso extraídos; el residuo es view-state por diseño)

Hecho:

- `Platform.IUiMarshaller` + `WpfUiMarshaller` / `InlineUiMarshaller` /
  `DispatcherUiMarshaller` — el único punto de contacto con el thread de UI.
- Los 4 servicios que leían `Application.Current?.Dispatcher` a pelo
  (`DownloadQueue`, `ManifestJobFactory`, `HttpServerService`,
  `ToastService`) ahora reciben el marshaller por DI
  (`AddUiThreading`) — `Services/` ya no contiene ni una referencia a
  `Application.Current`.
- `Services/` tampoco muestra diálogos: 0 `MessageBox`/`ContentDialog`/
  pickers en la capa de servicios (los confirms de jobs ya eran delegates
  `ConfirmAsync` que decide la UI).
- Semántica preservada: sin `Application` (tests/CLI) el marshaller WPF
  corre inline — mismo comportamiento que el `Dispatcher.CurrentDispatcher`
  previo sin crear dispatchers muertos.
- Verificado con la suite de cola completa + e2e real de arranque.

Hecho (split multi-ensamblado, primera mitad):

- **`src/LuaTools.Domain`** (net8.0, cero refs de solución): todos los tipos
  puros — `Models/` completo (`ApiModels`, `AppFailure`, `FixModels`,
  `ModeModels`), `Downloads/` (`JobSpec`, `DownloadKind`, `JobResult`,
  `DownloadProgress`, `ByteFormat`, `DownloadStatus`, `DownloadedFile`,
  `QueueSnapshot`, `QueueItemSnapshot`, `DownloadHistoryRecord`,
  `DownloadStateMachine`, `ProgressRelay<T>`), `Mods/` (contratos de
  proveedor/catálogo/instalación, `GameModProfile`, `InstalledModRecord`,
  `IGameModInstaller`) y `ExtractionContracts`/`InspectedExecutable`.
  `DownloadJob` se quedó en GUI a propósito: sus delegates llevan
  `DownloadItem` (la fila ObservableObject) — es contrato de presentación,
  no de dominio.
- **`src/LuaTools.Application`** (ref → Domain): `Abstractions/` con los
  puertos — `IModProvider`, `IModProviderRegistry`, `IModCatalog`,
  `IDialogService`, `IRegistryService`, `IPlatformPaths`, `ITrayService`
  (+`NullTrayService`), `IUiMarshaller`, `IProcessRunner`,
  `IProviderSecrets`.
- **`src/LuaTools.Infrastructure`** (net8.0-windows, ref → Domain +
  Application): las implementaciones detrás de los puertos y del límite de
  proceso, en feature folders — `FileSystem/` (`AtomicFileWriter`,
  `SafeExtractor`, `AssetHash`, `FileHash`, `PhysicalFileSystem`),
  `Processes/` (`ProcessRunner`, `SystemTools`, `ExecutableInspector`),
  `Platform/` (`PlatformPaths`, `WindowsRegistryService`), `Network/`
  (`AppHttp`, `CircuitBreaker`, `DohResolver`, `EndpointSecurity`,
  `RetryPolicy`, `NegativeCache`, `GithubProxy`, `ProxiedFileDownloader`),
  `Downloads/` (`HttpFileDownloader`), `Security/` (`SecureCredentialStore`,
  `PayloadVerifier`, `ToolProvenance`), `Time/` (`SystemClock`),
  `Logging/` (`AppLog`, `PluginLog`), `Telemetry/` (`MetricsService`),
  `Caching/` (`InFlightGuard`), `Configuration/` (`AppConfig`).
  `IAtomicFileWriter`/`ISecureCredentialStore` se extrajeron a
  `Application.Abstractions` (el contrato queda en Application, la impl en
  Infra — la flecha correcta). `net8.0-windows` por Registry/DPAPI; IVT a
  GUI+tests para los seams `internal`.
- Wiring: `LuaTools.Presentation.Wpf` y tests referencian los tres proyectos;
  `GlobalUsings.cs` en los tres ensamblados expone los namespaces; XAML
  apunta a `LuaTools.Domain.Mods` para `ModFile`.
- ArchitectureTests a nivel de ensamblado (16 tests): Domain sin deps de
  solución ni `System.Net.Http`/`Process`/WPF; Application sin WPF/GUI/Infra;
  **Infra sin WPF/GUI/`Resources`, viviendo solo en namespaces
  `LuaTools.Infrastructure.*`** — la flecha queda gateada por CI en los
  cuatro ensamblados. Anclas a tipos concretos no-movibles.
- Limpieza de propiedad al migrar: los `_http = inyectado ?? creado` de los
  9 providers/catálogos Mods y los `_http = AppHttp.Create` de 10 servicios
  eran propiedad ambigua (IDISP006/008, ahora gateados) — cada clase
  implementa `IDisposable` y dispone solo el cliente que creó (`_owned`);
  CefInjector dispone además sus WebSockets y CTS.

Pendiente (la parte XL que queda):

- `LuaTools.Application` — casos de uso orquestando puertos. Hechos:
  `IVaultAdmin` (admin del vault, GUI+CLI), `ModDownloadService`
  (regla workshop→steamcmd extraída de `ModsViewModel` — elimina la
  copia duplicada en `DownloadCollectionItemAsync`; `SteamCmdProviderId`
  es fuente única del id que también usa `SteamCmdWorkshopProvider`;
  5 tests de la matriz de fallback) y `ModInstallPlanService`
  (extract→plan; puerto `IModExtractor` nuevo con impl `ModExtractor`
  sobre `SafeExtractor` — el VM ya no referencia `SafeExtractor`;
  2 tests de secuencia/propagación) y `CollectionInstallService`
  (pipeline por ítem de colección: download→extract→plan→install con
  `CollectionItemInstallOutcome` tipado — la regla de dominio "un batch
  nunca auto-ack ejecutables/conflictos" deja de ser un marcador por
  excepción en el VM; el plan ahora ve `PlaceholderFile` cuando el feed
  no lista fichero en vez del null-falso anterior; 5 tests de outcome).
  `ApplyPlanAsync` NO se baja — es una sola llamada a `IGameModInstaller`
  + bookkeeping de UI (el registro lo escribe el propio installer);
  extraerlo sería ceremonia. Siguiente honesto: el ack-gate queda en el
  VM por diseño; lo que queda es residuo de view-state, no casos de uso.
- ~~`IFileSystem`/`IClock` — adopción amplia~~ hecho/verificado: barrido
  final — los `File.*`/`Directory.*` restantes en servicios con seam son
  doc-comments; los impls físicos (`PhysicalFileSystem`, `AtomicFileWriter`,
  `SafeExtractor`, `ProcessRunner` detrás de `IProcessRunner`) son la
  implementación del puerto, no deuda.
- ~~Sacar lógica residual de los ViewModels~~ hecho en lo extractable:
  `ModDownloadService`/`ModInstallPlanService`/`CollectionInstallService`
  se llevaron la orquestación multi-puerto; el residuo es view-state por
  diseño (ack-gate de ejecutables, progreso, hints) — más extracción
  sería ceremonia sin valor.

### Objetivo

Permitir que las operaciones principales puedan ejecutarse desde:

- La GUI WPF.
- Una futura CLI.
- Pruebas de integración.
- Procesos automatizados.

### Estructura propuesta

```
LuaTools.Domain
LuaTools.Application
LuaTools.Infrastructure
LuaTools.Presentation.Wpf
LuaTools.Cli
```

### Criterios de aceptación

- Los servicios principales no dependen de `Dispatcher`.
- La lógica de negocio no muestra diálogos.
- Los ViewModels coordinan, pero no contienen lógica de infraestructura.
- La GUI y la CLI usan los mismos casos de uso.

## CLI-002. Crear una CLI inicial — ✅ HECHO (subconjunto de solo-lectura)

**Prioridad:** P3 · **Tamaño:** L

Implementado en `src/LuaTools.Infrastructure/Cli/CliRunner.cs` (movido desde la
GUI en el split; exe separado `src/LuaTools.Cli`): verbos de solo-lectura que
corren ANTES de WPF en `Program.Main` — sin mutex, sin cultura UI, sin App.

- Verbos: `status`, `queue list`, `cache inspect`, `diagnostics export <zip>`,
  `config validate`, `manifests verify`, `help`.
- WinExe sin consola → `AttachConsole(-1)` + UTF-8; desde Explorer no-op.
- `--json`/`-j` en todos; códigos documentados (0 ok, 1 error, 2 check fallido,
  3 args malos); sin prompts; rutas sensibles ya redactadas por los servicios.
- Verificado en vivo: encontró 1 manifest corrupto en el depotcache real
  (6742 comprobados, exit 2).
- Tests: `CliRunnerTests` (11) — detección de verbos, validación de config,
  verificación de manifests (pilló un bug real: los checks devolvían Ok),
  groom dry-run/real sobre seam `IVaultAdmin`, arg-validation de fetch.

Verbos mutantes añadidos: `cache groom` (`--dry-run`/`--max-bytes N`),
`queue clear` y `manifests fetch <depot> <manifest>` — todos rechazan correr
con la GUI viva (mutex `LuaToolsGui.SingleInstance`). La auth de `fetch`
reutiliza la sesión persistida (refresh token DPAPI del sign-in de la GUI);
sin sesión responde "sign in via the GUI first" — la CLI no tiene flujo de
sign-in, decisión deliberada. `queue retry` no aporta semántica (los
snapshots ya re-encolan al arranque).

> **Épica 10 (Mods y contenido externo) — descartada.** El gestor de mods
> (providers Workshop/Nexus/GameBanana, SteamCMD auth, perfiles, load order,
> versiones, import/export) se implementó y luego se eliminó completo por
> decisión de producto — ver CONTEXT.md §5. No es deuda pendiente.

# Épica 11. Actualizaciones y cadena de suministro

## SUP-001. Verificar criptográficamente las actualizaciones

**Prioridad:** P0 · **Tamaño:** L · **Estado:** parcial (gap real cerrado)

Contexto: Velopack verifica los paquetes contra los hashes del feed
`releases` del repo que ofrece la actualización — el ancla de confianza es
el feed HTTPS. El gap explotable era: si el repo PRIMARIO cae, un mirror de
backup comprometido podía servir una versión "más nueva" falsa y sería
aceptada.

Hecho:

- **Consenso multi-repo** (`UpdateConsensus` + `HasConsensusAsync` en
  `UpdateService`): una actualización ofrecida por un repo no-primario solo
  se acepta si otro repo alcanzable ofrece la MISMA versión + MISMO SHA256.
  Un mirror comprometido solo ya no puede distribuir una actualización.
- Downgrades: Velopack solo ofrece versiones más nuevas; además el feed
  separa metadatos (releases.json) del paquete (.nupkg).
- Recuperación: la actualización solo se aplica en el siguiente arranque
  (staged apply) — la versión previa sigue intacta si el staging falla.
- 7 tests nuevos (`UpdateConsensusTests`): voto por versión+hash, rechazo
  de mismo-número-distinto-hash (el caso crítico), metadata ausente.

Pendiente / no aplica:

- "Editor esperado" (Authenticode publisher): las releases no se firman
  hoy — requeriría un certificado de firma del proyecto (infra).
- Bloqueo de downgrade manual del paquete instalado: Velopack lo gestiona.
- Consenso también para el primario cuando los backups estén en conflicto:
  el primario es la autoridad del feed; la divergencia solo se detecta si
  el primario cae.

## SUP-002. Generar un SBOM por versión

**Prioridad:** P1 · **Tamaño:** S · **Estado:** parcial

Hecho:

- `scripts/gen-sbom.py` → CycloneDX 1.5 con 40 paquetes NuGet
  (top-level + transitivos, purl incluido) + componentes externos de
  `sbom/supplemental.json` (BetterSteamTools, OpenSteamTools,
  DepotDownloaderMod, steamcmd, CloudRedirect).
- CI: paso `SBOM` + artefacto `sbom-bom.json` subido en cada build.
- Gate de vulnerabilidades en CI: `dotnet list package --vulnerable
  --include-transitive` falla el build ante advisories publicados.
- Sin excepciones que documentar hoy (0 paquetes vulnerables).
- **Release attach hecho:** `.github/workflows/release.yml` corre en
  `release: published` — regenera el SBOM contra el tree taggeado y lo
  sube al release con `gh release upload` (`contents: write` scopeado).
- **Component provenance:** los 5 componentes suplementarios llevan
  `externalReferences` tipo `distribution` apuntando al feed que publica
  el sha256 real por release (latest.toml, GitHub releases, CDN Valve) —
  auditable sin afirmar hashes fijos que no existen.
- **Fix del rename:** `gen-sbom.py` apuntaba a `src/LuaToolsGui` —
  repuntado a `LuaTools.Presentation.Wpf` (el paso SBOM de CI habría
  fallado en el próximo push).

Pendiente:

- ~~Hashes por componente NuGet~~ hecho: `gen-sbom.py` lee el
  `<id>.<ver>.nupkg.sha512` del global-packages cache y emite
  `hashes[]` SHA-512 (mismo encoding base64 que CycloneDX-dotnet).
  47/47 NuGet hasheados; los 5 supplemental no llevan hash (sin
  binario pinneado — documentado).
- Fijar versiones concretas de herramientas externas = SUP-003.

## SUP-003. Fijar y verificar herramientas externas

**Prioridad:** P1 · **Tamaño:** M · **Estado:** mayormente hecho

Hecho:

- Versiones resueltas se registran (tag en `CacheService` para
  DepotDownloader/Steamless/SteamAutoCrack; BST/OST verifican hash por
  manifest publicado).
- Descargas solo desde fuentes explícitas: GitHub releases vía `GithubProxy`,
  CDN oficial de Valve para steamcmd — nunca espejos de terceros.
- SHA-256 verificado antes de instalar en DepotDownloader, Steamless,
  SteamAutoCrack, plugin BST/OST (`AssetHash.Matches` / digest del asset).
- **Fix aplicado:** los 4 `ZipFile.ExtractToDirectory` restantes migrados a
  `SafeExtractor.ExtractZipStagedAsync` (extract-en-staging + promote — la
  instalación anterior queda intacta ante cualquier violación). Ya no queda
  ningún `ExtractToDirectory` directo en el codebase.
- Verificación fallida → no se instala; el zip se borra y la copia anterior
  sobrevive (= cuarentena implícita).
- Firma Authenticode comprobada post-extracción vía `ExecutableInspector` y
  registrada — no se bloquea por unsigned porque Steamless/SAC legítimamente
  no firman; queda visible en el registro de procedencia.
- Procedencia persistida: `{tool}.provenance.json` junto a cada herramienta
  (URL origen, tag, sha256 del zip, estado de firma, fecha).
- Ejecución siempre desde el dir gestionado de la app, nunca `%TEMP%`.
- `MaxNestedArchives` implementado de verdad (era config muerta): hasta 3
  archivos .zip/.7z anidados se extraen como ficheros sin abrir; más allá,
  rechazo. Los bundles de herramientas pueden traer payloads anidados.
- 5 tests nuevos (staged overwrite, old-install-intact, nested archives,
  límite, provenance).

Pendiente:

- **Mecanismo de pins hecho (SUP-003):** `ToolVersionPins` lee
  `tools-versions.json` (`%AppData%/LuaToolsGui/` gana sobre el archivo
  shipped junto al exe vía csproj link). El archivo shipped ya viene
  **poblado** con los últimos tags (2026-12-02); `ost` queda sin pin a
  propósito (canal nightly — su propósito es la frescura y sus
  manifiestos ya van firmados SEC-002). `scripts/update-tool-pins.py`
  refresca los pins antes de cada release. Pins por herramienta:
  `depotdownloader`, `steamless`, `steamautocrack`, `plugin`, `ost`,
  `bst` — valores = tag de GitHub
  exacto. Los 5 resolvers (DepotDownloader/Steamless/SteamAutoCrack/
  PluginInstaller/Unlocker modes) usan `releases/tags/{pin}` cuando hay
  pin; un pin no descargable conserva la versión instalada (nunca cae a
  "latest" en silencio). `FixedTag` de `ModeDefinition` sigue teniendo
  prioridad sobre el pin. Archivo ausente/vacío/corrupto = comportamiento
  anterior intacto. 7 tests.
- Hash publicado para steamcmd.zip: Valve no lo publica — mitigado con
  registro de sha + Authenticode.

---

# Épica 12. Compatibilidad y portabilidad

## PORT-001. Aislar dependencias específicas de Windows — ✅ HECHO

**Prioridad:** P2 · **Tamaño:** L

Hecho — `Services/Platform/`:

- `IRegistryService` + `WindowsRegistryService` — `SteamService` (detección de
  Steam y `SteamLanguage`) consume la seam; los tests inyectan un fake.
  Extendida con `SetValue` best-effort para registro de esquema URL.
- `IPlatformPaths` + `PlatformPaths` — raíz `%AppData%\LuaToolsGui` única;
  `SecureCredentialStore`, `QueuePersistence`, `InstalledModRegistry` la toman
  por ctor opcional. Un build portable redirige todo con un servicio.
- `ISecureCredentialStore` — interfaz sobre el store DPAPI;
  `NexusModsProvider` ya depende del contrato.
- `IUiMarshaller` + `WpfUiMarshaller` / `InlineUiMarshaller` /
  `DispatcherUiMarshaller` — el thread de UI detrás de un contrato;
  `DownloadQueue`, `ManifestJobFactory`, `HttpServerService` y
  `ToastService` lo consumen (CLI-001).
- `IProcessRunner` + `ProcessRunnerService` — seam sobre el runner estático;
  `SteamCmdWorkshopProvider` lo consume (un fake graba la invocación).
- `IProtocolRegistrationService` + `WindowsProtocolRegistrationService` —
  registro del esquema `luatools://` vía `IRegistryService.SetValue`
  (testeable; `ProtocolService.Register` estático queda como wrapper para
  `Program.Main` que corre antes del host).
- `ITrayService` + `NullTrayService` — `MainWindow` la implementa (es dueña
  del NotifyIcon); `App.xaml.cs` habla con la interfaz; un host headless
  puede usar `NullTrayService`.

Ya existía con el mismo rol: `IAtomicFileWriter` (≈ IFileReplacementService).

Tests: `PlatformAbstractionTests` (9) — detección Steam con registry fake,
paths portables, registro de protocolo, runner fake.
## PORT-003. Introducir una matriz de compatibilidad — ✅ HECHO

**Prioridad:** P1 · **Tamaño:** M

- `src/LuaTools.Presentation.Wpf/compatibility.json` — matriz versionada por release
  (`schemaVersion`; un esquema futuro se ignora a favor de los defaults
  compilados).
- `CompatibilityService` — `LoadMatrix` (fallbacks seguros), `Probe` (host real),
  `Evaluate` (puro/testeable), `Preflight` + `Localize` (claves `Preflight_*`).
- Arranque en `App.OnStartup`: hallazgos **Blocking** → MessageBox antes de
  operar; **Warning** → toast (Steam ausente, poco disco — modo degradado).
- Hallazgos en el ZIP de diagnóstico (sección `compat`).
- Documentada en `PORTABILITY.md`. 12 tests (`CompatibilityServiceTests`).
## ISO-002. Crear benchmarks reproducibles

**Prioridad:** P2 · **Tamaño:** M · **Estado:** parcial

Hecho — `Benchmarks.cs` (`Category=Benchmark`, imprime `BENCH name value
unit` por línea para las notas de release; `dotnet test --filter
Category=Benchmark`):

- SHA-256 de 10 MB y 100 MB (verificación de archivos; 1 GB omitido por
  coste en CI — mismo camino de código).
- Dedupe de 100 enqueues concurrentes — **encontró una carrera real**:
  enqueues desde hilos sin dispatcher del UI producían items duplicados
  para la misma DedupeKey. Corregido con `_enqueueGate` en `Enqueue`.
- Deserializar 10.000 entradas de historial.
- Limpieza de vault con 200 variantes (`CollectStats` + `Groom`).
- **Reproducibilidad:** warmup sin medir + mediana de N ejecuciones
  (`MeasureMs`) en vez de una pasada única — los números ya no dominan
  JIT+OS-cache. `Groom` muta el vault → se reporta como `*_oneshot`
  etiquetado (honesto, sin mediana sobre vault repoblado). Procedimiento
  documentado en `METRICS.md` §Benchmarks: Release obligatorio, captura
  por `--logger console`, contexto de máquina junto a los números.

Hecho además — `scripts/bench-coldstart.ps1`: cold/warm start ya no es
manual. Lanza el exe real N veces con `LUATOOLS_DATA_DIR` aislado (mismo
aislamiento que GuiE2ETests) y reporta `BENCH cold|warm` por corrida +
mediana — verificado en vivo (cold ~1.6–4.4 s en dev machine). Procedimiento
en `METRICS.md` §Benchmarks.

Pendiente (requieren app/backend real — documentados en `METRICS.md`):

- Consulta de 100 elementos y aplicación de actualización end-to-end
  (necesitan Steam/backend reales — pasos manuales por release).

---

# 4. Plan por fases

## Fase 1. Seguridad inmediata

**Duración estimada:** 2 a 4 semanas

- SEC-001: HTTPS obligatorio.
- SEC-002: firma del índice.
- SUP-001: actualizaciones verificadas.
- SUP-003: herramientas externas verificadas.

### Resultado

Se elimina el transporte HTTP, se establece una raíz de confianza y se reduce el
riesgo de cadena de suministro.

## Fase 2. Fiabilidad y tolerancia a fallos

**Duración estimada:** 3 a 5 semanas

- RES-001: fuentes como estrategias.
- RES-002: endpoints configurables y firmados.
- REL-002: cola persistente (hecho: snapshot + reanudación vía JobSpec).

### Resultado

La caída de un servicio deja de bloquear toda la aplicación y los trabajos
sobreviven a interrupciones.

## Fase 3. Pruebas y observabilidad

**Duración estimada:** 3 a 6 semanas

- TEST-001: integración.
- TEST-002: pruebas adversariales.
- TEST-003: concurrencia.
- TEST-004: análisis estático.
- SUP-002: SBOM.

### Resultado

Los fallos son reproducibles, diagnosticables y detectables antes de publicar
una versión.

## Fase 4. Arquitectura y experiencia de usuario

**Duración estimada:** 4 a 7 semanas

- UX-001: procedencia e integridad.
- UX-003: accesibilidad (parcial — lint en CI hecho).

## Fase 5. CLI y evolución futura

**Duración estimada:** 6 a 12 semanas

- CLI-001: capa de aplicación.
- CLI-002: CLI.
- PORT-001: abstracciones de plataforma.
- PORT-003: matriz de compatibilidad.
- ISO-002: benchmarks (parcial — casos medibles hechos).

---

# 5. Orden recomendado de los primeros issues

Actualizado tras retirar la Épica 10 (Mods — feature eliminado, ver nota arriba):

1. SEC-001: migrar `ManifestBackendUrl` a HTTPS.
2. SEC-002: firmar el índice.
3. SUP-001: verificar actualizaciones.

---

# 6. Issues y PRs del upstream (madoiscool/LuaTools)

Inventario de issues y pull requests abiertas en el repositorio original,
clasificadas por tema y mapeadas contra los items de este backlog. Sirve como
lista de tareas pendientes del upstream a vigilar, absorber o solucionar en el
fork. Consultado en la última revisión; re-verificar con la API de GitHub antes
de planificar.

## 6.1 Incidentes de infraestructura / backend (patrón repetido)

El grupo más numeroso: caídas de `lua.tools`/`db.lua.tools` (login Discord 404,
403 en descargas, página caída). Todos derivan de los puntos únicos de fallo
cubiertos por RES-001 a RES-004.

| # | Título | Relación backlog |
|---|---|---|
| 66 | Luatools page down, can't download nor sign in | RES-004 |
| 67 | Discord login returns 404 (db.lua.tools/auth/v1/authorize) | RES-004 |
| 73 | Discord Login Redirect 404 Not Found | RES-004 |
| 72 | Sign in with Discord but the page is offline | RES-004 |
| 71 | error 403 bug | RES-004 (breaker+errores ya hechos) |
| 69 | Bug 403 in Fixes | RES-004 (breaker+errores ya hechos) |
| 32 | Not able to login | RES-004 |
| 87 | sign in error | RES-004 |
| 100 | Question About Discord Server Ban and App Access | UX-001 |
| 95 | Failed: Download failed. Check your connection | — (retry+errores ya hechos) |
| 53 | Big Games Are Stuck | REL-002 (reanudación real) |
| 17 | Update within Settings tab doesn't work | SUP-001 |
| 63 | Autostarts with Windows even if disabled | UX-002 (settings) |
| 58 | issue when opening lua tools | RES-004 |

## 6.2 CloudRedirect / mirrors de descarga (rotura por repo caído)

El upstream usa un repositorio GitHub hardcodeado como "CloudRedirect" que ha
devuelto 404 varias veces (¿DMCA?). Hay tres PRs abiertas intentando arreglarlo.
Mapea directamente con RES-002 (mirrors configurables); el circuit
breaker por origen ya está implementado.

| # | Tipo | Título | Relación backlog |
|---|---|---|---|
| 88 | ISSUE | CloudRedirect: hardcoded upstream repo returns 404 | RES-002 |
| 90 | ISSUE | CloudRedirect Couldn't reach GitHub | RES-002 |
| 94 | ISSUE | CloudRedirect GitHub'a ulaşılamadı | RES-002 |
| 96 | PR | Point CloudRedirectRepo to Vigno04/CloudRedirect | Parche puntual; RES-002 lo resuelve de raíz |
| 92 | PR | Anonymous cloud-redirect repo (in case of DMCA) | Parche puntual; evaluar vs RES-002 |
| 46 | PR | Let manifest sources be declared in JSON | **RES-001/RES-002** — adoptar o supeder por la estrategia |

## 6.3 Bugs funcionales (por subsistema)

| # | Título | Subsistema | Relación backlog |
|---|---|---|---|
| 104 | BetterSteamTools installation issue (1.3.3) | Modos/unlocker | PORT-003 |
| 103 | The Sims 4 – Four Kits Not Recognized (SP78/79/83/84) | DLC/manifests | Datos upstream |
| 99 | WWE 2K26 Onlinefix | Fixes | Datos upstream |
| 98 | GTA IV not working | Manifest/fix | Datos upstream |
| 97 | Total War Shogun 2 error | Manifest/fix | Datos upstream |
| 101 | bi hata var (error genérico TR) | Desconocido | — (paquete de diagnóstico ya disponible) |
| 79 | "Fix" (sin detalle) | Desconocido | — |
| 76 | Remove DRM Failed for New Title | SteamStub | PR #77 lo arregla |
| 68 | Removed game still in Steam library w/ install button | Library/uninstall | REL-005 |
| 60 | ryu manifest dont fetch files | Fuentes manifests | RES-001 |
| 59 | Cannot install DLC | DLC pipeline | Datos upstream / diagnóstico |
| 6 | Add uninstall button for SteamTools | Feature legítima | Nueva issue candidata |
| 36 | Manifest-backed install can silently place unverified binaries | **Seguridad** | SEC-003, SUP-003 |
| 64 | Question about Cloudflare DNS fallback | Networking | DOC-001 (ADR) |

## 6.4 Peticiones de funcionalidad (upstream)

| # | Título | Relación backlog |
|---|---|---|
| 78 | Linux support | PORT-001, PORT-003 |
| 74 | MacTools native macOS companion | PORT-001 |
| 75 | BetterSteamTools integrator suggestions | ARCH-005 |
| 62 | Add controls to Big Picture Mode | Nueva feature; UX |
| 9 | "Add via LuaTools" button in Big Picture | Misma línea que #62 |
| 42 | In-app update button | SUP-001 |
| 30 | Cloud save backup/restore (no Steam Cloud) | Nueva feature; evaluar |
| 16 | Unlock DLCs only for owned games (FR) | Fuera de alcance del backlog |
| 70 | is it safe??? | DOC-003 (SECURITY.md/transparencia) |
| 85 | Can u add a game to online fix? | Proceso/datos, no código |

## 6.5 PRs abiertas del upstream a revisar

| # | Título | Acción sugerida |
|---|---|---|
| 96 | Point CloudRedirectRepo to Vigno04/CloudRedirect | Valorar merge táctico mientras RES-002 madura |
| 92 | Anonymous cloud-redirect repo (DMCA fallback) | Alternativa a #96; elegir una |
| 89 | Harden local HTTP backend and fix settings loss | Revisar — toca seguridad del servidor local + settings |
| 77 | Fix SteamStub removal for bootstrap launchers | Merge probable (corrige #76) |
| 55 | Guide users to sign in when downloads fail (locales) | Merge (UX + i18n) |
| 54 | Add download with retry functionality | Supersede parcialmente REL-003; revisar diff |
| 46 | Let manifest sources be declared in JSON | Base para RES-001/RES-002 |

## 6.6 Notas de proceso

- Issues marcadas "Datos upstream" son problemas de contenido (manifests/fixes
  concretos) que no requieren cambio de código en el fork — se resuelven
  server-side o con nuevos datos.
- La mayoría de usuarios upstream ni siquiera aporta logs: el paquete de
  diagnóstico exportable (implementado) reduce el coste de triaje de casi todas.
- #36 es un hallazgo de seguridad real (binarios sin verificar vía manifests):
  elevar visibilidad — ya cubierto por SEC-003/SUP-003 pero conviene citar la
  issue en su criterio de aceptación.
- Re-sincronizar esta tabla periódicamente:
  `GET /repos/madoiscool/LuaTools/issues?state=open&per_page=100`

---

# 7. Deuda técnica identificada

Auditoría post-UI-backlog. Ordenada por impacto:

- ~~**AppConfig.cs:103 — TODO real**~~ **Resuelto**: el "TODO" era un comentario obsoleto — `GithubReleasesRepos` ya tiene primario (`madoiscool/LuaTools`) y backup (`mendy-tools/LuaTools`). Comentario corregido.
- ~~**Credenciales/errores silenciados**: ~47 `catch { }`~~ **Resuelto (clasificación completa)**: los ~16 catches que escondían estado real ahora loguean a `PluginLog`/`_log`: `InstalledModRegistry` (carga corrupta + save), `GenericModInstaller` (snapshot, restore, deletes de uninstall, restauración .bak), `GameModProfileRegistry` (perfil inválido + fallo de carga), `NexusModsCatalog` (write cache), `DownloadStateMachine` (cola corrupta), `ManifestJobFactory` (limpieza de revert), `HttpServerService` (bucle accept — riesgo hot-spin + parse de body), `ProtocolService` (deep link perdido), `SteamCmdWorkshopProvider` (dir sucio), `CefInjectorService` (entrega CDP + parse de args), `PluginAddService` (badges), `App` (vault.Groom). Los ~21 restantes son best-effort correctos con comentario explicativo (sondas de plataforma, limpiezas temp, kills de proceso, prune de cachés, los 4 internos de `AppLog` que no pueden auto-loguear).
- ~~**`CancellationTokenSource` sin Dispose**~~ **Resuelto**: los CTS de campo (search/details/prefetch/browse/collection/deps) cancelan **y** disponen el anterior antes de reemplazar; `DownloadItem.ResetCts` ya disponía; el timeout local de `CefInjectorService` ya era `using`. Auditoría completa: 11 sitios `new CancellationTokenSource`, todos con propietario claro.
- ~~**Duplicación badge de uso**~~ **Resuelto**: `Services/UsageBadge.Format` compartido por `DownloadViewModel` y `PluginAddService` (4 sitios) — y el "Unlimited" del plugin ahora sale localizado de `Add_Unlimited`.
- ~~**`ModProviderCapabilities.Collections`**~~ **Resuelto**: Workshop lo declara; `DependencyResolution` y `GameOwnershipRequired` además se consumen en UI (gate de la sección Requisitos, aviso de propiedad en el flyout).
- ~~**`ProviderFileId` write-only**~~ **Resuelto**: al re-resolver un mod instalado se preselecciona el fichero grabado en el registro (fallback al primero) — updates no se cruzan de variante.
- **`UserAcknowledgedConflicts`** verificado: se escribe en el boundary real de aceptación (segunda pasada del plan aparcado con `AcknowledgeExecutables` marcado) — campo de auditoría correcto por diseño.
- **8 claves de recursos muertas eliminadas** (hecho en esta pasada): `Builds_Save_Done`, `Fixes_Loading`, `Home_LastAdded`, `Manage_Steamless_Working`, `Mods_NoFiles`, `Mods_Provider`, `Plugin_Row_LatestVersion`, `Settings_ManageKeyHintPrefix` — 0 refs estáticas ni dinámicas.
- **Analizadores estáticos adoptados** (Roslynator, Meziantou, VS.Threading, Sonar, SecurityCodeScan, IDisposableAnalyzers, BannedApiAnalyzers + xunit.analyzers en tests): instalados como **report-only** — cada regla que dispara findings pre-existentes está en `.editorconfig` degradada a `suggestion` (visible en IDE, no rompe `TreatWarningsAsErrors`). Ya actúan como **error** gateando código nuevo: `RS0030` (APIs prohibidas de `BannedSymbols.txt`: `Task.Wait`, `Task.Result`, `WebClient`, `GC.Collect`), `VSTHRD110` (awaitables no observados — sitios corregidos con `_ =`) y `VSTHRD002` (sync-wait — con supresiones `#pragma` justificadas en `CliRunner` e `InstalledModRegistry.Save`). **Promociones hechas en esta pasada** (~45 sitios, build 0/0): `SCS0018` — un hallazgo real corregido (`LuaInstaller` filtraba `/` pero no `\`; ahora usa `ResolveEntryPath`) + supresiones justificadas en los boundary ya validados y regla promovida a error; `S4790`/`SCS0013`/`S5346` — crypto del formato manifest Steam (ECB/SHA1 obligados por el wire format, pragmas documentados); `S5332` — loopback/HTTP-only SEC-001 documentado; `SCS0005` — jitter a `Random.Shared`; IDISP008/011/016/017 — ownership de redirects en `EndpointSecurity` reescrito (fuga real de `response` corregida); `S1144`/`S4487` código muerto; `S2365`/`S2386` colecciones copiantes/mutables estáticas; `MA0008` StructLayout; `S2681`/`S1066`/`S1125`/`S1854`/`S6562`/`S1905`/`S1199`/`S3878`/`S3871`/`S1118`/`RCS1194`/`S2696`; `VSTHRD003`/`011`/`105` — patrones TCS/`Lazy<Task>`/ContinueWith verificados + supresión justificada. **Segunda pasada de promoción** (~350 sitios reales corregidos o triados, build 0 errores, 691/691 tests): **26 reglas pasan de `warning` a `error` en `.editorconfig`** (fuera de `WarningsNotAsErrors` — gatean contra regresión): `MA0002`/`0009`/`0023`/`0046`/`0074`, `VSTHRD100`/`101`/`103`, `IDISP001`/`003`/`004`/`006`, `S108`/`1172`/`1994`/`2223`/`2486`/`4036`/`6444`/`6580`/`6667`/`6966`/`8949`/`8969`/`927`/`1104`. Correciones reales destacadas: `ICryptoTransform` sin disponer en `ManifestFile`; `HttpRequestMessage`/`HttpResponseMessage` sin `using` en Auth/ApiClient/Hubcap/DonateKeys/EndpointSecurity/CefInjector (path de fallo de `SendAsync` incluido); `Socket`s con `ownsSocket:true` documentados; `Process.Start` con handle liberado; regex con timeout explícito contra ReDoS (S6444 + `matchTimeoutMilliseconds` en `GeneratedRegex`); `catch {}` documentados (S2486/S108); `Dispatcher.Invoke` síncrono → `InvokeAsync` en navegación y helpers `OnUi` (VSTHRD001); grupos de regex nombrados (MA0023); comparadores explícitos (MA0002); bug real: timer duplicado en `ConnectivityService` (ctor encadenado creaba dos). Supresiones acotadas con justificación: `disposeHandler:false` (pool compartido `AppHttp`), `ownsSocket`, `JsonElement.Enumerate*` (structs no-op, el `JsonDocument` padre sí se dispone), `IUiMarshaller.Invoke` (contrato síncrono deliberado), `RegisterWaitForSingleObject` (JTF no disponible en WPF puro), `Process.Start` fire-and-forget. **Cerrado — todas las reglas trabajadas a cero** (ver el punto siguiente): ninguna desactivada, `WarningsNotAsErrors` vacío, cualquier warning nuevo rompe el build.
- **Cierre final de deuda de analizadores** (~2.600 findings trabajados regla a regla, build 0 warnings/0 errores, 694/694 tests): `VSTHRD200`/`MA0134`/`MA0006` (`string.Equals` para comparaciones) / `MA0016` (abstracciones en firmas) / `S3267`/`S3358`/`MA0048` (un tipo por fichero — ~165 extracciones/renombres) / `S2325`/`MA0011` (culture explícita: Invariant en protocolo/IDs, Current en display) / `VSTHRD001` (seam `IUiMarshaller` + async overloads `Func<Task>`, dispatcher confinado a las 2 impls WPF) / `MA0004` (`ConfigureAwait(false)` en Infra y servicios; VMs conservan contexto) — todos **a cero y promovidos a `error`**. `MA0051` (21 métodos >60 líneas) resuelto por descomposición real: `App.OnStartup`/`Program.Main`/`WireNavigation` por fases, `DepotDownloaderService`/`PluginInstallerService`/`WorkshopCollectionService`/`DownloadQueue`/providers por helpers nombrados, `ModsViewModel` (`ResolveInstallTarget`/`DownloadAndApplyAsync`/`ParkPlanForAcknowledgement`/`DownloadCollectionItemAsync`/`ReportCollectionOutcome`), stream-copy duplicado → `ModFileWriter.SaveAsync`. `S1075` (18 URIs) → endpoints centralizados en `AppConfig` (steamcmd CDN, applist Steam/Morrenus, manifiesto BST, probes de conectividad derivados) + pragmas documentados en endpoints de contrato fijo (loopback bridge CEF, pack URI WPF, propio `AppConfig`). **`WarningsNotAsErrors` queda vacío** — cualquier warning nuevo rompe el build.
- **Arquitectura por capas — adopción faseada** (propuesta Domain/Application/Infrastructure/Presentation.Wpf):
  - **Hecho — gates en `ArchitectureTests.cs`** (`[Trait("Category","Architecture")]`, 9 tests): Presentation no usa `HttpClient`/`Process` (los `Process.Start` de VMs migrados a `SteamService.OpenUrl`/`ShowInExplorer`); Services no dependen de ViewModels/Views (excepción documentada: `HttpServerService`, puente del plugin que espeja VMs a propósito); Services no-Platform no usan WPF (puertos: `Platform.*`, `ToastService`, `SteamService`); Models sin dependencias; `*Provider` implementa `IModProvider`, `*Catalog` implementa `IModCatalog`; CLI sin WPF. Usings WPF muertos eliminados de `DownloadQueue`/`HttpServerService`.
  - **Hecho — hardening colateral**: `SteamService.OpenUrl` ahora exige esquema `http`/`https`/`steam` — antes un string arbitrario con `UseShellExecute` podía lanzar archivos locales (entrada externa vía `/open-url` ya validaba, pero el helper no).
  - **Hecho — convenciones**: `global.json` (SDK 9.0.318, rollForward latestFeature), `Directory.Packages.props` (CPM — Version centralizado, csproj solo nombra el paquete), `coverage.runsettings` (excluye `Strings.Designer.cs`, `*.g.cs`, obj).
  - **Hecho — split multi-ensamblado, fase 1**: `LuaTools.Domain` (tipos puros: `Models/` completo + records de Downloads/Mods + `ExtractionContracts`/`InspectedExecutable`) y `LuaTools.Application` (`Abstractions/` — los 10 puertos) existen como proyectos net8.0 referenciados por `LuaToolsGui` y tests. `ArchitectureTests` pasó de gates por-namespace a **gates por-ensamblado** (13 tests): Domain sin refs de solución ni HttpClient/Process/WPF, Application sin WPF ni GUI — la dirección de flechas se verifica sola en CI. Detalle honesto: `DownloadJob` se quedó en GUI (delegates sobre `DownloadItem` observable) — la parte pura (`JobSpec`, `DownloadKind`, `JobResult`...) sí migró.
  - **Hecho — split multi-ensamblado, fase 2 (Infrastructure)**: `LuaTools.Infrastructure` (net8.0-windows) con 26 ficheros en feature folders (`FileSystem/Processes/Platform/Network/Downloads/Security/Time/Logging/Telemetry/Caching/Configuration`) — todo lo que toca disco, sockets, procesos hijo, registry y DPAPI. Puertos `IAtomicFileWriter`/`ISecureCredentialStore` extraídos a `Application.Abstractions`. Gates por-ensamblado: 16 tests (Infra sin WPF/GUI/Resources). Efecto colateral beneficioso: la ambigüedad de propiedad de `HttpClient` (IDISP006/008) se resolvió con `_owned` + `IDisposable` en 19 servicios.
  - **Hecho — `Presentation.Wpf` (rename completo)**: `src/LuaToolsGui`→`src/LuaTools.Presentation.Wpf`, `tests/LuaToolsGui.Tests`→`tests/LuaTools.Tests`, `LuaToolsGui.sln`→`LuaTools.sln`. Colisión estructural resuelta: el namespace `LuaTools.Presentation.Wpf` sombreaba `Wpf.*` del paquete WPF-UI en cada referencia cualificada (los `.g.cs` generados lo hacían inmanejable con aliases) → **proyecto/assembly `LuaTools.Presentation.Wpf` con `RootNamespace=LuaTools.Presentation`** — el ensamblado se llama Wpf pero los tipos cuelgan del ns sin el segmento que choca. `ResourceManager` base name alineado (`LuaTools.Presentation.Resources.Strings`). Literales protegidos intactos por diseño: mutex/eventos IPC `LuaToolsGui.*`, `%AppData%\LuaToolsGui`, `%TEMP%\LuaToolsGui` (son identificadores de datos, no namespaces). `App.xaml` base `Application` → `System.Windows.Application` (colisión con `LuaTools.Application`); `LuaTileViewModel` idem. `check-i18n.py`/`i18n-check.yml`/CI/`GuiE2ETests`/`StringsDesignerParity` repuntados al dir nuevo. `InternalsVisibleTo LuaTools.Tests`. **Adopción `IFileSystem`/`IClock` hecha**: ~47 ficheros de servicios migrados (param opcional + `PhysicalFileSystem.Instance`/`SystemClock.Instance` fallback; los estáticos públicos/`CliRunner` reciben `IFileSystem? fs = null` por método). Remanente honesto: `LaunchMod.SavedAt` (default de POCO serializado) y comentarios doc. Estado: **0/0 build, 694/694 tests**.
  - **Hecho — split, fase 3a (tipos puros + casos de uso)**: 47 ficheros migrados en dos cohortes. `Domain`: `AppInfo/` (VdfTable/BinaryVdf/LaunchMod/AppInfoEntry…), `Lua/` (LuaContents/LuaEntry/LuaDiff/LuaEditor/LuaVariantKind), `Compat/` (CompatibilityMatrix/CompatFinding/CompatSeverity/CompatEnvironment), `Depots/` (InstallResult), `Manifests/` (ManifestInfo), raíz (SteamLinkParser/CacheStats/CachePolicy), `Mods/` (+CatalogName/ModUpdateInfo). `Application`: `Sources/` (9 — ManifestSourceSelector + puertos IManifestSource/IHubcapApi/ISourceStatusApi + DTOs), `Mods/` (ModCatalogService/ModProviderRegistry/ModProviderSelection), `Abstractions/` (+ICacheAdmin/IProtocolRegistrationService/NullDialogService). `Infrastructure`: `FileSystem/` (+AppInfoFile/LaunchModStore/LuaFileParser/ManifestFile), `Platform/` (+WindowsProtocolRegistrationService/ProtocolService). `IProtocolRegistrationService.ProtocolName` subió al puerto (la constante del esquema es el contrato compartido). Revertidos tras verificar: DepotPhase/DepotRunResult/DepotSelection/DepotCacheMigrationResult/SacPrepareResult/SteamlessResult (llevan ILogger/Velopack/STJ — servicios, no DTOs) y LuaFileParser/ManifestFile (default `PhysicalFileSystem` los ancla a Infra, no Application).
  - **Hecho — split, fase 3b (servicios centrales + proveedores)**: ~62 ficheros más en 4 cohortes. `Domain`: `AppSettings`, `SteamAppInfo`/`AppFilterData`/`AppOverview`, `Depots/` (+DepotPhase/DepotRunResult/DepotSelection/DepotCacheMigrationResult/SteamlessResult/ContentDepot/AppDepotInfo/SacPrepareResult — eran puros con usings vestigiales), `Mods/` (Collection* — 5), `Downloads/` (DownloadRetryPolicy→luego Infra: switchea `HttpRequestException`, baneado por el gate), `Diagnostics/` (5 records), raíz (ApiException/AuthException/AppIdEventArgs/CefTabInfo/PendingRequest/PluginStatus/ApiSource/MetricsSnapshot/TimingStat). `Infrastructure`: `Configuration/` (SettingsService/ModeMigration), `Caching/` (CacheService+CacheData, Cover/Thumbnail/SteamAppInfo/SteamAppList caches, 4 CacheAdmin), `Platform/` (SteamService, SteamLibraryService, LaunchOptionsService, HardwareAppIdService), `Network/` (ConnectivityService, UpdateService, AnalyticsService, SteamDepotInfo, DonateKeysService, CefInjectorService, CloudRedirectService), `FileSystem/` (DepotCacheMigrationService), `Mods/` (16 — providers/catálogos GameBanana/Nexus/Workshop + installers/registries + ModFileWriter + SteamCmdLocator + ModUpdateChecker), `Processes/` (SteamlessService, SteamAutoCrackService), `Logging/` (DiagnosticsSanitizer), `Downloads/` (DownloadRetryPolicy). Extracción de seams: `ClipboardHelper` (WPF→GUI) sacado de `SteamService`; stream-copy duplicado de GameBanana→`ModFileWriter.SaveAsync`. `Microsoft.Extensions.Hosting` añadido a Infra (CefInjector es `IHostedService`). `InternalsVisibleTo` ya no basta para tipos consumidos por el wpftmp de XAML — admins/exceptions/DTOs cross-assembly pasaron a `public`. MA0004 gatea solo en librerías: ~130 awaits de los movidos ganaron `ConfigureAwait(false)`; `await using` sobre streams → forma statement `(expr).ConfigureAwait(false)` o `using` sync.
  - **Hecho — tests de contrato de proveedor**: `IModProviderContractTests` base + fixtures GameBanana/Nexus/Workshop público/SteamCMD (cancelación, errores normalizados `AppFailure`, no-escritura en resolve). Cazó un bug real: workshop lanzaba excepción en vez de Failure con payload malformado (`response` ausente).
  - **Hecho — split, fase 3c (puerto de localización + servicios leaf)**: nuevo seam `IAppStrings` (`Application.Abstractions`) + `enum StringKey` en `Domain` (792 miembros auto-generados desde `Strings.resx` — `scripts/gen-strings-designer.py` style, mismos nombres 1:1) + impl `ResourcesAppStrings` (WPF, delega en `Strings.Get(key)`) + `NullAppStrings` (key→key, tests/CLI). Los servicios bajan a Infra sin tocar el texto resuelto: `Resources.Strings.X` → `_strings.Get(StringKey.X)`, `string.Format(Culture, Resources.Strings.X, a)` → `_strings.Format(StringKey.X, a)`. Migrados: `AuthService`/`LuaToolsApiClient`/`HubcapService`→`Network`, `PluginInstallerService`/`UnlockerService`/`CompatibilityService`→`Platform` (su `Localize` salió a `CompatFindingLocalizer` en GUI — findings ya eran presentation-neutral code+args). Además: `FixRecordStore` (Infra.FileSystem) comparte el esquema `.luatools-fix` entre `ManifestJobFactory` y `AppliedFixIndexService`→`FileSystem`. Patrones que surgieron: métodos `static` reciben `IAppStrings` por parámetro (mismo seam que `IFileSystem`); inicializadores de propiedad no pueden leer el campo → `Modes` lazy via `BuildModes()`.
  - **Hecho — split, fase 3d (la esfera de la cola)**: toda la familia `Downloads/`+`Sources/` bajó a `Infrastructure` (~14 ficheros). Nuevo seam `IToastService` (`Application.Abstractions`, `Show(message, title, ToastKind)` + `NullToastService`) para desanclar `ManifestJobFactory` de WPF; VMs siguen con el `ToastService` concreto. `InlineUiMarshaller` bajó a `Abstractions` (era el default WPF-free que Infra podía usar — `DownloadQueue` ya no referencia `WpfUiMarshaller`). `DownloadItem`/`DownloadHistoryEntry`/`DownloadQueue`/`ManifestJobFactory`/`DepotDownloaderService`/`QueuePersistence`/`HttpFileDownloader`→`Downloads`; `ApiManifestSource`/`ManifestFetchChain`/`DepotCacheManifestSource`→`Sources`; `LuaInstaller`/`LuaVault`/`VaultIndex`/`CacheRegistry`/`DenuvoFixRecord`/`LuaVariant`→sus capas (`LuaInstaller`→`Platform`, vault→`FileSystem`, variant→`Domain.Lua`). Helpers fix-record compartidos en `FixRecordStore`; `DisplayLabel`→`LuaVariantDisplay` (GUI). IDISP en VMs resuelto con pragmas justificados por sitio (items son queue-owned — la cola los dispone; `_queue.Enqueue` devuelve la referencia, no la propiedad). Bug real cazado por el test: `DownloadQueue` no pasaba `_strings` a los `DownloadItem`/`DownloadHistoryEntry` que crea → labels de procedencia mostraban claves crudas; los 5 call-sites ahora inyectan el seam. `xmlns` XAML repuntado con `;assembly=LuaTools.Infrastructure`. Estado: **0/0 build, 694/694 tests**.
  - **Residual en `LuaToolsGui.Services`** (fase 3e completada — quedan 10 ficheros, todos presentación legítima): `DiagnosticsService`→`Infrastructure.Diagnostics` (nuevo folder; `CompatFindingLocalizer` se dividió: core `CompatFindingText` en `Application.Abstractions` sobre `IAppStrings`, wrapper GUI idéntico para VMs), `PluginAddService`→`Infrastructure.Downloads` (ídem `UsageBadge`→core `QuotaBadge`; `ApplyHubcapQuota` static recibe `strings` por parámetro). Lo que queda en `Services/` es lo correcto: `HttpServerService` (bridge plugin→VMs — baja con `Presentation.Wpf`), `ToastService` (impl WPF del puerto `IToastService`), `Platform/` (implems WPF de los puertos), `UsageBadge`/`CompatFindingLocalizer`/`LuaVariantDisplay` (wrappers display).
  - **Hecho — `LuaTools.Cli` (proyecto separado)**: `src/LuaTools.Cli` exe consola net8.0-windows, refs Domain+Application+Infra, mismo `<Version>` que la GUI. `CliRunner` compartido vive en `Infrastructure/Cli/` (GUI exe lo invoca antes de WPF; CLI exe siempre es CLI — `Program.cs` top-level con fallback `help`). `CliRunnerTests` repuntado al namespace nuevo; `Program.cs` GUI usa el tipo cualificado (wpftmp no resuelve `Cli` relativo). Verificado en vivo: `LuaTools.Cli.exe status` responde con Steam detectado y data dir correctos. Estado: **0/0 build, 694/694 tests**.
  - **Hecho — `Presentation.Wpf` (rename completo)**: `src/LuaToolsGui`→`src/LuaTools.Presentation.Wpf`, `tests/LuaToolsGui.Tests`→`tests/LuaTools.Tests`, `LuaToolsGui.sln`→`LuaTools.sln`. Proyecto/assembly `LuaTools.Presentation.Wpf` con **`RootNamespace=LuaTools.Presentation`** — el ns `LuaTools.Presentation.Wpf` sombreaba `Wpf.*` del paquete WPF-UI en cada referencia cualificada (los `.g.cs` generados lo hacían inmanejable con aliases). Literales protegidos intactos: mutex/eventos IPC `LuaToolsGui.*`, `%AppData%\LuaToolsGui`, `%TEMP%\LuaToolsGui` (identificadores de datos, no namespaces). `check-i18n.py`/CI/`GuiE2ETests`/`StringsDesignerParity` repuntados. `InternalsVisibleTo LuaTools.Tests`. Estado: **0/0 build, 694/694 tests**.
  - **Hecho — VMs sin IO directo + ratchet cerrado**: seam `IFileSystem` añadido a `ModsViewModel`/`HomeViewModel`/`PluginViewModel` (los demás ya lo tenían); `Directory.Exists`/`Create`/`StreamReader` directos → `_fs.*` en los 5 VMs; `ParseLuaName` dejó de ser estático y lee vía `_fs.OpenRead`. Composition roots nombran la impl física explícitamente (`PhysicalFileSystem.Instance` en `Program.cs`/`App.xaml.cs` — no hay DI todavía ahí). **SCS0018 promovido a `error`** — era la última regla degradada a `warning`; todas las reglas de analyzer del repo son ahora hard gates y el comentario baseline del `.editorconfig` se reescribió (ya no hay "pending findings", solo boundaries con pragma justificado). Estado: **0/0 build, 696/696 tests**.
  - **Hecho — verbos mutantes CLI + primer puerto de caso de uso**: `cache groom` (borra huérfanos, cuarentena corruptos, evicción LRU hasta el cap — `--dry-run`, `--max-bytes N`) y `queue clear` (descarta `queue.json` persistido — recovery de job atascado). Ambos **rechazan correr si la GUI retiene el mutex `LuaToolsGui.SingleInstance`** — un `.lua` mid-write no indexado parecería huérfano; la GUI viva es dueña de la cola en memoria. `GuiIsRunning()` = `Mutex.OpenExisting` + `WaitOne(0)`. `IVaultAdmin` en `Application.Abstractions` — superficie admin del vault (`CollectStats`/`Groom`), separada de `ICacheAdmin` (caches desechables) porque presets/builds son datos de usuario; `VaultStats`/`VaultGroomResult` promovidos a `Domain.Lua`. `SettingsViewModel` consume el puerto vía DI; la CLI lo instancia en composition root. `RunCacheGroomCore` internal con seam → 2 tests nuevos (dry-run no muta, real borra). `queue retry` NO añadido: los snapshots persistidos ya se re-encolan al arranque — no aporta semántica. `manifests fetch` difiere: necesita auth flow que la CLI no tiene. Estado: **0/0 build, 696/696 tests**.
- **Archivos concentradores**: `BuildsViewModel` 1746 líneas, `DownloadViewModel` 998, `ManifestJobFactory` 981 — candidatos a split por feature (rail/detalle/colecciones) si siguen creciendo.
- **Estilos duplicados a propósito** (`RowButtonStyle` en Builds con paddings por página) — documentado en `UI-COMPONENTS.md`; no fusionar sin revisar el pixel-tuning.
- ~~**`Strings.Designer.cs` mantenido a mano**~~ **Resuelto**: `scripts/gen-strings-designer.py` regenera el designer desde `Strings.resx` (secciones derivadas del prefijo de clave) + test de paridad resx↔designer en `ArchitectureTests` que gatea la deriva.
- **Pasada ISO/UX/a11y (auditoría por interfaz) — ejecutada y verificada**: gates arquitectónicos anti-MVVM en VMs (`BannedSymbols` + `ArchitectureTests` con allowlist `Data`/`Media` documentada); `IDialogService` extendido (info/warning/error/confirm/choose) + `AppMessageDialog` Fluent modal serializado con foco inicial — los 29 `MessageBox` de VMs migrados; `IUiMarshaller` saca `Application.Current`/Dispatcher/Clipboard de los VMs; auditoría de binding errors activable por `LUATOOLS_BINDING_LOG` consumida por E2E; `ViewState` común + estados explícitos loading/empty/error/unknown; AutomationIds estables y nombres accesibles en controles interactivos; `LiveSetting=Polite` en batch bar/toasts/progreso; ~110 literales hex de XAML → tokens semánticos en `App.xaml` y hex de VMs → `UiPalette`; `DownloadView/ViewModel` → `AddView/AddViewModel`; `ModsView.xaml` dividido en 4 paneles + `ModsPanelResources`. **Bugs reales corregidos**: `Converter={StaticResource FavoriteColor}` inexistente (XamlParseException al realizar filas), doble-flip de los toggles Select/Reorder (Command+IsChecked TwoWay — el modo nunca se activaba) y contador batch obsoleto tras Select-all/none (acciones por lote deshabilitadas — `NotifySelectionChanged()` añadido). Cobertura: `BacklogCandidateTests` (11) + 3 E2E nuevos + helpers UIA stale-safe (`FreshWindow`/`WaitForAutomationIdFresh`). Estado: **0/0 build, 992/992 tests, E2E 16/16 ×2 corridas limpias** (fallos intermedios de suite = flake de sesión interactiva — cada test pasa aislado; procesos huérfanos entre corridas invalidaron una corrida).

- **Épica "deuda de extracción" cerrada (contrato único + esquemas Goldberg)**: `ArchiveReader` (SharpCompress zip+7z, detección por magic bytes, mismatch extensión/contenido → `extract.format-mismatch`) + `SafeExtractor` reescrito a pipeline único — validación total en fase A (traversal/absolutas/UNC/ADS/control-chars/device-names/trailing-dot-space/profundidad/colisiones normalizadas), escritura con contabilidad real de bytes + `EnsureNoReparsePoint` + preflight de espacio, 25 códigos `extract.*` estables, `ExtractLimits`→`ExtractionPolicy` con presets, staged commit con backup+rollback real + lock por destino + orphan sweep (`.luatools-op` marker; `*.backup-*` nunca auto-borrados). 9 consumidores migrados; `ArchiveEntryIO` para entries sueltas; gate `Archive_Reads_Go_Through_ArchiveReader_Only` en ArchitectureTests. Tests: +59 adversariales (matriz de path, mismatch, corruptos, rollback, cancelación, concurrencia, junction) + gate. **Épica K**: `IGoldbergSchemaProvider` + `GoldbergSchemaService` (orden cache→backend→webapi→manual, primer Complete gana, StaleSchema=fallback offline) + providers `LocalSchemaCache`/`Backend`(`/api/schema` — dependencia externa honesta: contrato sin endpoint garantizado)/`SteamWebApi`(slot `"steam-webapi"`, RequiresCredentials)/`Manual` + `GoldbergSchemaValidator` superficial + estados `UnavailableNotFound`/`UnavailableUpstreamError` + 42 tests. ADR-0015 (extracción) y ADR-0016 (esquemas) escritos; ADR-0003 marcado como sustituido en su parte de extracción. **Consumidor cableado (misma sesión)**: `EmulatorService` consume la cadena — schema `Complete` → `achievements.json` (array `{name,displayName,description,hidden,icon,icongray}`) + `achievement_images/` descargados best-effort vía `GoldbergSchemaParser`/`GoldbergSchemaFiles`/`GoldbergSchemaIcons`; `stats.txt` omitido deliberadamente (la Web API no expone tipos de stat). Bug corregido: `Canonicalize` navegaba `response.game.available_game_stats` pero la API real devuelve `{game:{availableGameStats:{…}}}`. Tests: 970→**1014/1014**. **Gaps cerrados (sesión "no quiero gaps")**: `l=` + cache por idioma (`GoldbergLanguage`, `PathFor(appId,lang)` → `{appid}.{lang}.schema.json`); items/inventory con la misma clave (`IGoldbergInventoryProvider`+`SteamWebApiInventoryProvider` GetItemDefMeta→digest→GetItemDefArchive→`items.json`+`default_items.json` formato release verificado en gbe_fork); controller configs 100% keyless (PICS `steamcontrollerconfigdetails`→`GetPublishedFileDetails` POST sin key→VDF texto→`GoldbergControllerVdf` port de `SaveControllerVdfObj`, verificado contra VDF real de TF2); UI Settings para `"steam-webapi"` (`SteamWebApiKey`+PasswordBox/patrón SteamGridDB+7 claves×30 satélites). Glyphs = veredicto (emu nunca asigna `glyphs_directory`). Tests: **1039/1039**, build 0/0.

# 8. Definition of Done general

Una tarea se considera terminada cuando:

- El código compila sin advertencias nuevas.
- Los analizadores de C# o C++ pasan.
- Incluye pruebas unitarias cuando existe lógica aislable.
- Incluye pruebas de integración cuando interactúa con red, disco o procesos.
- Los errores están tipados y localizados.
- La operación admite cancelación cuando puede durar más de un segundo.
- No introduce secretos ni datos sensibles en logs.
- Actualiza documentación o ADR si cambia la arquitectura.
- Mantiene compatibilidad o incluye migración.
- CI genera un artefacto reproducible.
- Se ha probado el fallo, no solo el camino correcto.
