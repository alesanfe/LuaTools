# ADR-0018: Incorporación de los ports Linux de terceros (nicetrykiddo, Kanax01)

Estado: aceptado — análisis completo, incorporación por fases
Fecha: 2026-12-03
Decisión de producto: el maintainer desbloquea LT-LINUX-003 e instruye incorporar el trabajo de ambos forks.

## Fuentes analizadas (verificado commit a commit, licencia MIT en ambos — compatible con atribución)

| Fork | Divergencia vs upstream | Tamaño núcleo | Enfoque |
|---|---|---|---|
| nicetrykiddo/LuaToolsLinux | +32 commits | ~140 KB | App nativa mono-proyecto (src/LuaToolsLinux), lógica autocontenida |
| Kanax01/LuaTools-Linux | +34 commits | ~374 KB | Port Avalonia completo (src/LuaToolsGui.Linux) sobre la estructura vieja |

## Hallazgo arquitectónico decisivo

Ambos forks se basan en la estructura **monolítica vieja** (`src/LuaToolsGui`). Nuestro fork reestructuró
todo a capas limpias (`Domain`/`Application`/`Infrastructure`/`Presentation.Wpf`) — reestructuración que
upstream no tiene. **Un merge es imposible**: reintroduciría el monolito. La incorporación es un **port
selectivo** de su lógica Linux-específica a nuestras capas.

## Qué tiene cada uno (inventario verificado)

### nicetrykiddo — lógica de integración, honestidad documental ejemplar
Su LINUX.md es una matriz de paridad con estado de verificación por feature (qué está testeado en CI,
qué compila pero no se verificó en vivo, qué NO está portado: cola de descargas, CDN depot, plugin DLL,
auto-updater, 29 idiomas). Componentes:

- `DepotKeySync`: preview + escritura segura en config.vdf con backup byte-preservado — la semántica es portable; el código no (duplica Vdf que ya tenemos como TextVdf)
- `SteamLibrary`: lectura de appmanifest/libraryfolders en Linux
- `GameFixInstaller`: fixes reversibles con backups atómicos (par de apply/revert verificado en fixture)
- `IntegrationProbe`: detección de SteamFlipper/SLSsteam/ACCELA/Millennium — solo filesystem
- `SessionStore`: tokens con chmod 0600, sin cifrado en reposo — decisión documentada, mejorable con secret-service
- Detección nativa + Flatpak de Steam

### Kanax01 — producto completo, modelo de integración SLSsteam

- UI Avalonia 11.3 Fluent + MVVM CommunityToolkit (mismo toolkit MVVM que usamos en WPF)
- **Modelo de integración documentado en README**: licencia vía `AdditionalApps` de SLSsteam
  (~/.config/SLSsteam/config.yaml, backup antes de escribir); contenido vía slsteam-moon como loader o
  DepotDownloader bundled en vanilla; appmanifest acf + publicación de manifests para que Steam no borre
  la instalación; intercepción del diálogo INSTALL
- `SteamShimWatchService`: watchdog que relanza Steam con LD_AUDIT si arranca sin shim — patrón
  settle/cooldown anti-bucle bien pensado (4s poll, 8s settle, 2min cooldown)
- `installer.sh`: self-contained publish, desktop entry, prefijo configurable, auto-install del SDK
- Depende de DepotDownloader externo y loaders de terceros — la cadena de suministro necesita pinning

## Qué se porta, qué se reescribe, qué se descarta

| Componente | Destino en nuestra arquitectura | Acción |
|---|---|---|
| Detección Steam nativa+Flatpak | `Infrastructure/Platform/LinuxSteamLocator` | PORTAR como lógica pura testeable (slice 1, en este commit) |
| Semántica DepotKeySync (preview/backup/rollback) | `Infrastructure` depot-key providers existentes | REESCRIBIR sobre nuestro TextVdf — ya tenemos el 80% |
| Matriz de paridad LINUX.md | `PORTABILITY.md` + checklist LT-LINUX en backlog | INCORPORAR como documento de verificación viva |
| Modelo integración SLSsteam/moon | ADR + `Infrastructure/Platform` (slice posterior) | PORTAR modelo; la escritura real va tras feature flag |
| Patrón shim-watchdog (settle/cooldown) | slice posterior del host Linux | PORTAR patrón, no código (depende de su SteamService) |
| Fixes reversibles apply/revert | `LuaInstaller` ya tiene atomic writes; añadir revert-index | REESCRIBIR sobre infra existente |
| UI Avalonia | nuevo `Presentation.Avalonia` reusando Application layer | REESCRIBIR — sus views referencian el monolito viejo; nuestro i18n×30 + gates son superiores a su inglés-only |
| SessionStore chmod 0600 | cuando exista auth en Linux | PORTAR + elevar a secret-service/keyring donde esté disponible |
| installer.sh/desktop-entry | packaging del host futuro | PORTAR casi literal — es shell genérico de calidad |

## Gaps que ninguno de los dos resuelve (honestidad de alcance)

- Descarga CDN de depots: nico no la portó; kanax delega en DepotDownloader externo
- El plugin inyectado en Steam (companion DLL) es Windows-only por naturaleza — en Linux
  el equivalente son los loaders de terceros (SLSsteam/moon), fuera de nuestro control de calidad
- Nada de esto es verificable end-to-end sin un desktop Linux real con Steam — WSL compila pero no
  valida la integración; la matriz de paridad marca qué necesita validación en vivo

## Fases de incorporación (desbloquea LT-LINUX-003)

1. **Slice 1 (este commit)**: `LinuxSteamLocator` — detección nativa/Flatpak/manual como lógica pura
   con seams inyectados, tests en Windows. Compila en el target net8.0 neutro.
2. Slice 2: depot-key sync Linux sobre TextVdf + backup/rollback (semántica de nico)
3. Slice 3: modelo SLSsteam (lectura/escritura config.yaml con backup) tras flag `Linux.SlssteamIntegration`
4. Slice 4: revert-index del installer (fixes reversibles)
5. Slice 5: host Avalonia mínimo (Add/Builds/Settings) reusando Application + i18n×30
6. Slice 6: watchdog shim + installer.sh + desktop entry

Cada slice compila en net8.0 neutro y se verifica en WSL; la validación en desktop real queda
registrada en la matriz de paridad por feature.

## Atribución

Licencia MIT en ambos forks. Los avisos de copyright de nicetrykiddo y Kanax01 se conservarán en los
archivos portados sustancialmente; este ADR sirve como registro de procedencia.
