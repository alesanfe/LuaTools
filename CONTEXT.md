# LuaTools — contexto del proyecto (briefing para investigación)

> Documento autónomo: contiene todo lo necesario para entender el proyecto, su arquitectura, los
> backends que consume, qué se ha hecho ya para reducir el acoplamiento a lua.tools, y el problema
> que queda por investigar. Última actualización: sesión de cierre de gaps con UI (local folder,
> feeds de providers, SteamGridDB, GameInfo ampliado + restore/diff-details/open-folder).

## 1. Qué es LuaTools

Cliente de escritorio Windows (WPF, .NET 8) para gestionar **manifests/lua de Steam**:

- Busca juegos y descarga "manifests" (paquetes con un `.lua` + `.manifest` de depots + claves)
- Los instala en Steam: `steam/config/stplug-in/<appid>.lua` + `depotcache/<depot>_<manifest>.manifest`
- El `.lua` contiene `addappid(appid)`, `addappid(depotid, 0, "<depotkey>")` y
  `setManifestid(depotid, "<manifestid>")` — un unlocker (OpenSteamTools/BetterSteamTools) lee esos
  ficheros y le dice a Steam que el usuario "posee" el contenido y con qué claves descifrarlo
- Gestiona modos de unlocker: **OpenSteamTools** (nightly, `madoiscool/OST-Nightly`),
  **BetterSteamTools** (estable, `madoiscool/BetterSteamTools`), **Custom**
- Inyecta un plugin compañero (**LTSP**) en las páginas de la tienda de Steam: el plugin habla con
  un servidor HTTP local de la app (`127.0.0.1:6767`) para añadir juegos sin abrir la GUI
- Descargas de depots reales vía `mendy-tools/DepotDownloaderMod` (Steam CDN + claves + manifest)
- 29 idiomas (30 resx), auto-update con Velopack, telemetría Umami anónima

Fork del usuario: trabajamos sobre `main` local == `upstream/main` (`9461259`) con ~243 archivos
modificados **sin commitear** (restructuración `src/LuaToolsGui` → capas `src/LuaTools.*/`).

## 2. Arquitectura

```
src/
  LuaTools.Domain/            tipos puros: AppSettings, SourceMeta, ManifestFetchRequest… (sin deps)
  LuaTools.Application/       abstracciones + estrategia de selección de fuentes
    Abstractions/             IFileSystem, IUiMarshaller, IPlatformPaths, IClock… (seams de test)
    Sources/                  IManifestSource, IPackCatalog, IPackProber, ManifestSourceSelector,
                              SourcePack/LoadedPack/PackSource/SourceKind, SourceCandidate
  LuaTools.Infrastructure/    implementaciones
    Configuration/            AppConfig (endpoints compilados), SettingsService
    Network/                  LuaToolsApiClient, GithubProxy, ManiLuaHubService, HubcapService…
    Downloads/                ManifestJobFactory (pipeline completo), DownloadQueue,
                              PluginAddService (vía headless del plugin), DepotDownloaderService
    Sources/                  SourcePackRegistry, PackSourceService, PackDepotManifestSource,
                              DepotCacheManifestSource, ApiManifestSource, ManifestFetchChain
    Platform/                 SteamService (rutas Steam, procesos), LuaInstaller
                              (instala .lua→stplug-in, .manifest→depotcache)
    Cli/                      CliRunner (verbos headless)
  LuaTools.Presentation.Wpf/  MVVM CommunityToolkit; Views/ ViewModels/ Services/
    Services/HttpServerService.cs   servidor local :6767 para el plugin LTSP
tests/LuaTools.Tests/         xUnit, 828 tests verdes
scripts/                      gen-strings-designer.py, gen-pseudoloc.py, check-i18n.py
```

Patrones clave:

- **DI** en `Presentation.Wpf/ServiceCollectionExtensions.cs` (Microsoft.Extensions.DI)
- **`IFileSystem`/`IPlatformPaths`** para todo IO testeable (`DataDir` = `%AppData%\LuaToolsGui`,
  honra `LUATOOLS_DATA_DIR`)
- **`ManifestFetchChain`**: cadena de `IManifestSource` por `Priority` para resolver `.manifest`
  de depots — depotcache local(0) → pack GitHub(5) → api lua.tools auth(10)
- **`ManifestSourceSelector.ResolveAsync`**: produce `SourceCandidate`s ordenados (filas del picker
  de Add) — keyed primero → packs → built-in keyless; `FastPickAsync` elige el primero `CanDownload`
- **`ManifestJobFactory`**: convierte una elección en `DownloadJob` (fetch → confirm → install) que
  corre en la `DownloadQueue` compartida (GUI, plugin y jobs restaurados usan el mismo camino)

## 3. Inventario de backends y límites

| Endpoint/servicio | Auth | Límite | Estado |
|---|---|---|---|
| `lua.tools/api/manifest/download` | Bearer Supabase | **25/día** (`DailyDownloadLimit`) | ✅ esquivado: fuentes pack + Ryuu directo (clave propia) + ManiLuaHub; API solo último eslabón |
| `167.235.229.108/check_apis` | UA fija `secretgoonpoon` | HTTP, IP única | no espejable; solo alimenta filas proxy — packs/Ryuu-direct/ManiLuaHub se sondean solos |
| `lua.tools/api/givemethemanifestpunk/{depot}/{manifest}` | Bearer | **120 req/10min** (cache-miss) | ✅ esquivado: `depotManifest` packs + `DepotAppIndex` + **`manifest.steam.run`** |
| `lua.tools/api/dlc/info` | Bearer | requiere cuenta | ✅ esquivado: `GetDlcInfoLocalAsync` vía steamcmd (keyless) |
| `lua.tools/api/dlc/generate` | Bearer | requiere cuenta | ⚠️ residual: packs `luaFile` → ManiLuaHub rawLua → API → lua mínimo local |
| `lua.tools/api/denuvo/listings`+`/fixes` | público | — | ✅ `DenuvoCatalogService` persiste última respuesta buena en `denuvo-cache.json` — la pestaña sobrevive outages con datos stale |
| `lua.tools/api/denuvo/download` slot `manifest` | Bearer + 25/día | — | ✅ esquivado: `FetchFixManifestAsync` packs→ManiLuaHub→API; invitados lo instalan |
| `lua.tools/api/denuvo/download` slot `fix` | Bearer + 25/día (signed R2 URL) | contenido en su R2 | ⚠️ mitigado: **Ryuu fixes** (`fixes.json` keyless + `/fixes/{f}` keyed, misma `X-Auth-Key`) + **ManifestDeX** (bypass/online-fix, `X-Manifestdex-Key` Pro) + importación manual |
| `lua.tools/api/me/supporter-status` | Bearer | — | solo se consulta con sesión iniciada (marca `IsSupporter` en filas; cero pérdida funcional sin cuenta) |
| `db.lua.tools` (Supabase REST `user_downloads`) | anon key + Bearer | — | ✅ reemplazado por `LocalUsageService` (`api-usage.json`): el badge "X/25" cuenta las descargas que realmente consumen cuota; el server count solo se usa con sesión iniciada |
| `hubcapmanifest.com` | key del usuario `smm_…` | **800/día propia** | inherente (clave del usuario) |
| `generator.ryuu.lol` | `X-Auth-Key` del usuario | **~50/día propia** | ✅ `RyuuService` directo: misma fuente que la fila proxy, sin cuenta lua.tools ni cuota compartida |
| `generator.ryuu.lol/files/fixes.json` | **keyless** | — | ✅ `GetFixesCatalogJsonAsync` + `DenuvoCatalogService.GetRyuuGamesAsync` (mismo snapshot `denuvo-cache.json`); los zips `/fixes/{f}` usan la misma `X-Auth-Key` que los manifests |
| `manifest.steam.run` (`/api/depot/{appid}`, `/api/download_manifest?depot_id=&manifest_id=`) | **keyless** | sin rate-limit visible | ✅ `SteamRunManifestSource` (Priority 7, entre packs y API) — sirve manifestids VIEJOS y no necesita appid; mata el residual de `givemethemanifestpunk` |
| `api.manifestdex.com` (`/api/cli/{bypass,online-fix}/{list,download-link}`) | `X-Manifestdex-Key` (membresía Pro) | links 30 min single-use | ✅ `ManifestDexService` (parseo defensivo `JsonDocument`); filas propias en Fixes + sección en Settings |
| `maniluahub.com` | keyless | — | ✅ integrado (prioridad natural); `FetchLuaQuietAsync`/`FetchZipQuietAsync` como fallback de DLC y fix-manifest |
| `steamtools.games` (`/api/files/{appid}/{lua,zip,key}` + `POST /api/generate`) | **keyless** | — | ✅ `SteamToolsService` (`IKeylessRegistryApi`, mismo contrato que ManiLuaHub): fila propia en el picker + fallback de DLC/fix-manifest; el POST generate minta bajo demanda solo en fetch real |
| `api.github.com` metadata | via `lua.tools/api/gh` (PAT 5000/h) | 60/h sin auth | ✅ atom para tags + GET condicional ETag (304 = gratis); `lua.tools/gh` queda como mirror más, no único camino |
| `github.com` raw/archive/releases | GithubProxy: direct → ghproxy.net → ghfast.top → gh.ddlc.top → **jsDelivr** (solo `raw.githubusercontent.com`) | jsDelivr ~20 MB/archivo | ✅ redundante + CDN independiente |
| `regix1/lancache-pics` (release `pics_depot_mappings.json`, 62 MB, actualiza cada hora) | keyless via GithubProxy | — | ✅ índice depot→app local (`DepotAppIndex`, ~4 MB compactados, refresh 24 h) |
| `store.steampowered.com` (storesearch/featuredcategories) | público | rate-limit Valve | cacheado |
| `api.steampowered.com` + `applist.morrenus.xyz` | público | — | ya con fallback |
| `steamtools.games/api/files/{appid}/{zip,lua}` | keyless | Cloudflare (GET ok, HEAD 403) | ✅ en pack del usuario |
| `analytics.lua.tools` (Umami) | — | — | telemetría |

## 4. Sistema de "source packs" (añadido en esta sesión)

Ficheros `.json` en `%AppData%\LuaToolsGui\sources\` declaran fuentes sin recompilar
(formato completo en `SOURCES.md`):

- `kind: manifestZip` → fila en el picker; URL con `{appid}` (zip con lua+manifests)
- `kind: luaFile` → fila en el picker; URL con `{appid}` (`.lua` suelto)
- `kind: depotManifest` → NO es fila; alimenta `PackDepotManifestSource` en la cadena de depots;
  URL con `{appid}` `{depotid}` `{manifestid}` (sirve `<depot>_<manifest>.manifest`)

Vetting: https-only, tokens requeridos por kind, nombres no reservados (`SourceMeta.All.Keys`),
schema ≤ 1, error por pack sin tumbar los demás. Sondeo: HEAD → GET de 1 byte si != 404
(Cloudflare devuelve 403 a HEAD). Fetch: `GithubProxy.DownloadAsync` con `mirrors` en orden.

**Fuentes keyed** (`auth` block, añadido en esta sesión): el pack declara `{"header": "X-Auth-Key",
"key": "ryuu"}` o `{"query": "auth_key", "key": "<slot>"}` — dónde va la clave y qué slot de
secretos la alimenta (`IProviderSecrets.KeyFor` → `SettingsService`; la clave NUNCA vive en el pack).
Sin clave configurada la fila sale `Locked` ("needs a key"), `HasGameAsync` responde false,
`FetchAsync` aborta con `Sources_Err_NeedsKey`. La credencial solo viaja a hosts que el pack nombra
explícitamente — los candidatos auto-generados (ghproxy/jsDelivr) nunca la ven.

**Diseño de orden**: keyed (Hubcap con clave propia) → **packs** → built-in keyless (lua.tools,
ManiLuaHub). Un pack es opt-in explícito sin cuota → gana FastPick sobre fuentes de 25/día.

**Pack built-in** (sesión actual): `SourcePackRegistry.BuiltinPackJson` declara los 3 repos de la
familia ManifestHub (`steamtoolsapp/ManifestHub`, `steamtools-games/ManifestHub3`, `SSMG64/ManifestHub2`
— todos comparten la estructura rama-por-appid con `{appid}.lua` + `{depotid}_{manifestid}.manifest`)
como 6 fuentes (luaFile + depotManifest ×3) con raw.githubusercontent + mirror jsDelivr. Carga por el
mismo vetting que los packs de usuario — es DATA, no código — y siempre ocupa `Packs[0]`.

**Toggle por pack** (sesión actual): Settings muestra una fila por pack con un `ToggleSwitch` —
off equivale a borrar el JSON pero sin tocar el archivo. Estado en `sources\_state\disabled.json`
(subcarpeta que el glob `*.json` nunca lee), keyed por **nombre de archivo**: borrar y re-añadir el
pack lo mantiene off. `IPackCatalog.Sources` expone solo el conjunto habilitado — picker, cadena
de depots y fallbacks DLC/fix lo heredan gratis; `Packs[].Sources` conserva lo declarado para la
UI. `SetDisabled` reconstruye `_sources` en caliente y `Reload` re-aplica el set. El pack
built-in (`FileName == "(built-in)"`, `SourcePackRegistry.BuiltinPackFileName`) no es desactivable:
`SetDisabled` lo rechaza y el switch se renderiza `IsEnabled=false`.

Dataset usado: ecosistema **ManifestHub** — una rama git por AppID con `{appid}.lua`,
`{appid}.json`, `<depot>_<manifest>.manifest`, `key.vdf`. 16 mirrors GitHub verificados (200 en
raw y archive), ~21 GB cada uno, 62k+ juegos. Pack activo del usuario:
`%AppData%\LuaToolsGui\sources\manifesthub3.json` (5 fuentes, 50 URLs).

## 5. Trabajo ya realizado (sin commitear)

- Eliminación completa del feature **Mods** (~100 archivos + DI + navegación + tests)
- Ports manuales de 7 PRs upstream al nuevo layout: #96/#92 (CloudRedirect repo), #77 (SteamStub
  fix), #54 (retry descarga), #55 (hint login), #89 (hardening HTTP server: per-user urlacl,
  validación Host/Origin, CORS por eco, `Match(method,path)`; `AddState.Busy`→Interlocked;
  `SettingsService.IsEmpty` por reflexión + `_saveGate`), #46 (source packs JSON, adaptado:
  integración por `ManifestSourceSelector` en vez de filas manuales + `depotManifest` nuevo)
- 246 claves resx huérfanas eliminadas (7.626 entradas en 31 ficheros) + Designer/qps-ploc regenerados
- **Desacoplamiento GitHub** (ítem 1 de la revisión externa): `GithubEtagCache` persiste
  (etag, body) por URL en `DataDir\github-etag.json`; `GithubProxy.SendAsync` hace GET condicional
  en `api.github.com` (If-None-Match; 304 → sirve el body cacheado y NO consume cuota REST);
  `GithubProxy.LatestTagAsync(repo)` resuelve el tag más reciente vía `releases.atom` (público,
  sin cuota, servible por los mirrors de descarga); `DepotDownloaderService` usa atom primero —
  el caso común "ya actualizado" no toca REST en absoluto
- **DLC info keyless** (ítem 2): `LuaToolsApiClient.GetDlcInfoLocalAsync` deriva `DlcInfo` de
  `SteamDepotInfo`/`api.steamcmd.net` (público, sin auth): "included" = depots del juego base con
  `dlcappid` coincidente, "missing" = depots propios del DLC no incluidos (shared excluidos).
  `AddViewModel.FetchAsync` prueba local primero y solo pide sign-in si steamcmd no describe
  ninguna de las dos apps — invitados obtienen info de DLC sin cuenta. `/api/dlc/generate`
  sigue siendo auth (generar el lua en cliente queda como hipótesis abierta)
- **Caché negativa persistente** (ítem 3): `NegativeCacheService` ahora carga/escribe
  `DataDir\negcache.json` (lazy-load + write-through; expiradas se descartan al cargar) —
  un reinicio honra ventanas Retry-After en curso en vez de re-golpear el host limitado
- **jsDelivr como CDN independiente** (doc 2, ítem 1): `GithubProxy.TryJsdelivr` añade
  `cdn.jsdelivr.net/gh/<owner>/<repo>@<ref>/<path>` como último candidato de toda URL
  `raw.githubusercontent.com` — los 16 mirrors de packs ganan su variante jsDelivr sin tocar el
  JSON (verificado: sirve `.lua` y `.manifest`; 404 en `archive/refs/heads` — los `manifestZip`
  no se benefician)
- **DepotDownloader cero-REST** (doc 2, ítem 2): `ResolveLatestReleaseAsync` = atom tag → REST
  condicional (con digests) → fallback `/releases/latest/download/<asset>` solo cuando API+caída
  total de mirrors (ese asset sintetizado va sin digest — trade-off documentado)
- **Índice depot→app local** (doc 2, ítem 3): `DepotAppIndex` descarga una vez
  `pics_depot_mappings.json` de `regix1/lancache-pics` (62 MB → ~4 MB compactos en
  `DataDir\depot-app-index.json`, refresh 24 h). `PackDepotManifestSource` resuelve appid por
  índice cuando el request no lo trae → CLI `manifests fetch <depot> <manifest>` es keyless-first
  vía packs (`TryPackFetch`), API solo si falla (`TryApiFetch`); `[appid]` sigue como arg opcional
- **Lua de DLC local-first** (doc 2, ítem 4): `ManifestJobFactory.CreateDlcJob` intenta el `.lua`
  del propio DLC en fuentes `luaFile` de packs (por appid del DLC, `PackSourceService.FetchAsync`)
  o genera lua mínimo `addappid(dlcId)` si el DLC no tiene depots propios; `api.GenerateDlcAsync`
  queda como fallback. `AddViewModel` ya no exige sign-in — invitados generan por la vía local
- **Keyed sources en packs** (sesión actual, ítem 3): schema `auth` en `SourceEntry`/`PackAuth` +
  vetting (header XOR query + slot obligatorio + chars válidos); `PackSourceService.ResolveAuth`
  (header/query param, `Locked` sin clave); headers restringidos a hosts declarados en fetch Y sondeo
- **Ryuu directo** (ítem 3): `RyuuService` (`generator.ryuu.lol/api/download/{appid}?file_type=
  manifest`, `X-Auth-Key` propia); la fila "Ryuu" del picker descarga directa con clave propia —
  ~50/día propia vs 25/día compartida, y `DownloadFromSourceAsync` la trata como hubcapWithKey
  (esquiva el gate de invitado). Settings → sección RYUU con PasswordBox+Paste+Save+Clear
  (`settings.RyuuApiKey` en el credential store)
- **Reencaminado de manifest download** (ítem 3): `CreateManifestJob` = pack → Hubcap → **Ryuu
  directo (con clave)** → ManiLuaHub → API
- **Slot manifest de denuvo por packs** (ítem 1): `FetchFixManifestAsync` = packs (manifestZip+
  luaFile) → `ManiLuaHub.FetchZipQuietAsync` → `/api/denuvo/download` — invitados instalan el slot
  manifest; el sign-in de `FixesViewModel` queda confinado al slot `fix`
- **ManiLuaHub como fallback** (ítem 2): `FetchLuaQuietAsync`/`FetchZipQuietAsync`/`IsLuaFile` en
  `ManiLuaHubService`; `FetchDlcLuaAsync` gana paso ManiLuaHub entre packs y `/api/dlc/generate`.
  OJO: su zip NO lleva `.manifest` de depot (solo lua+key.vdf) — no respalda `givemethemanifestpunk`
- **Listings denuvo persistidos** (ítem 4): `DenuvoCatalogService` — API primero, última respuesta
  buena en `DataDir\denuvo-cache.json` (JSON crudo por endpoint, sin expiración: datos stale > página
  vacía); `FixesViewModel` lo consume (ctor opcional, api como fallback en tests)
- **Contador local** (ítem 5): `LocalUsageService` (`api-usage.json`, rollover UTC diario); la
  grabación vive DENTRO de `LuaToolsApiClient.DownloadManifestAsync`/`DownloadDenuvoAsync` → cubre
  GUI+plugin+HTTP server+CLI. `AddViewModel.RefreshStandardUsageAsync` muestra el contador local a
  invitados; `supporter-status` solo con sesión
- **Importación manual de fixes** (ítem 6): `ManifestJobFactory.CreateFixImportJob` — el zip elegido
  se copia a temp (la cola borra el staged) y corre por `ApplyDenuvoFix` exactamente igual
  (backup+record+revert); `FixItemVm` no interviene; botón "Import fix zip…" en el flyout de Fixes +
  `IDialogService.PickOpenFile`
- **Ryuu fixes** (sesión actual): `fixes.json` keyless → `DenuvoCatalogService.GetRyuuGamesAsync`
  (snapshot en `denuvo-cache.json`); `RyuuFixCatalog` (Domain) sintetiza `DenuvoGameListing`/`DenuvoFix`
  (ids `ryuu:`, cover Steam CDN); `FixesViewModel` los fusiona en grid+flyout (`_externalFixes`),
  `CreateRyuuFixJob` descarga con la misma `X-Auth-Key`; `FixItemVm.Source/Href/Locked` despacha y
  bloquea sin clave. El gate de sign-in solo aplica a filas `Source is null`
- **SteamRunManifestSource** (Priority 7): `manifest.steam.run/api/download_manifest` — keyless,
  sirve manifestids viejos, NO necesita appid (ventaja sobre packs: cubre también el CLI); verificado
  descargando un `.manifest` real de 2.37 MB
- **ManifestDeX keyed** (`ManifestDexService` + `CreateManifestDexJob`): `bypass/list` +
  `online-fix/list` → filas propias con pseudo-href `manifestdex:{kind}:{appid}`; el download-link
  de 30 min solo se minta en el fetch; `settings.ManifestDexApiKey` + sección en Settings
- **steamtools.games** (`SteamToolsService` + `IKeylessRegistryApi`): mismo contrato keyless que
  ManiLuaHub (status + lua + zip quiet + download explícito); `FetchWithGenerateAsync` intenta GET y,
  en miss, `POST /api/generate` minta y reintenta — la generación NUNCA corre en un probe de status.
  Selector gana fila "SteamTools"; `Registries()` en la factory recorre [maniluahub, steamTools] en
  DLC y fix-manifest; el dispatch explícito del picker también la cubre
- `dotnet build` 0 errores/warnings; `dotnet test` **828/828**; `check-i18n.py` OK (813 claves × 30)

## 5b. Capa de datos públicos + herramientas locales (sesión "todo")

Nueva capa de features que no toca la cadena de manifests — info keyless + gestión local:

- **`SteamPublicApi`** (`Infrastructure/Network/`): GetAppList/v2, GetNewsForApp/v2,
  GetGlobalAchievementPercentagesForApp/v2, GetNumberOfCurrentPlayers/v1,
  GetSupportedAPIList/v1 — todos keyless, quiet-null, reportan a `ProviderRegistry`
- **`SteamCapabilityService`**: snapshot `steam-capabilities.json` (refresh 7 días) de qué
  interfaces Steam sirve anónimamente — `Supports(iface, method)` para auto-habilitar features
- **`PcGamingWikiService`**: resolve por NOMBRE vía `list=search` (appid.php va tras Cloudflare y
  cargoquery pide permisos — verificado) + `prop=revisions` wikitext → `PcGwProfile` (engines,
  badges ultrawide/HDR/controller/cloud/crossplay/local, rutas de saves/config). Regex con
  timeout + grupos nombrados + ExplicitCapture (reglas MA0009/S6444/MA0023)
- **`ProviderRegistry`**: outcomes por provider (Success/Transient/RateLimited/Unauthorized/
  Invalid) → estado (Healthy/Degraded/RateLimited/Offline/Unauthorized/…) + score 0..1. Cableado
  en `ManifestFetchChain` (una sola llamada cubre TODAS las fuentes — con `Classify`: ApiException
  429→RateLimited, 401/403→Unauthorized sticky, resto→Transient; cada llamada se cronometra y
  `LastLatencyMs`/`LastError` salen en el dashboard) y `SteamPublicApi`. `Unauthorized` es sticky
  (no se auto-cura); el cooldown de rate-limit es real, expira a 1 min. La cadena ahora tolera
  CUALQUIER excepción de una fuente (la recuerda y sigue; si nada sirve, la relanza envuelta en
  `DownloadAbortedException` — contrato que los callers ya esperan). Settings gana sección
  "Provider health" (peor primero: estado + latencia + último error) alimentada por `Snapshot()`
- **`SyndicationFeedService`**: parser Atom+RSS genérico con GET condicional ETag/Last-Modified
- **`SaveGameManager`**: `Discover` (rutas PCGW con `{{p|token}}`/`%ENV%` expandidas + carpetas por
  convención), `BackupAsync` zip, `RestoreAsync` con guarda zip-slip, retención 5/5/4/6
  (recientes/diarias/semanales/mensuales) vía `PruneList` puro
- **`LocalIntegrityService`**: snapshot SHA-256 `{rel→size+hash+mtime}` en `DataDir\integrity\
  {appid}.json` + `DiffAsync` (added/removed/modified; fast-path size+mtime antes de rehashear)
- **`DependencyDetector`** (estático): VC++ runtimes/.NET/DirectX/Vulkan vía registro (HKLM+HKCU,
  vista 64-bit y default, todo `using`) + `PeArch` lee el machine type del COFF sin ejecutar
- **`LaunchOptionManager`**: perfiles con nombre por juego en `launch-profiles.json` — NO escribe
  localconfig.vdf; construye el string exacto para pegar en Steam (`+ENV val` primero), valida
  (nombre, ≤1024 chars, sin chars de control, nombres de env vars seguros)
- **`DiskSpacePlanner`** (estático): `Plan` = required + temp + backup + margen; margen =
  max(10%, 5 GB); núcleo puro `PlanFreeSpace` testeable
- **`GameInfoVm` + sección "Game info"** en el flyout de Fixes: players online, últimas 3
  noticias, badges PCGW, rutas de saves, botones backup-saves e integrity-check. `FixesViewModel`
  gana param opcional `gameInfo` al final; `OpenGameAsync` llama `GameInfo.Load(appId, name,
  installDir)` y el VM ignora respuestas tardías si el usuario cambió de juego
- +16 tests (`LocalToolsTests.cs`): retención, expansión de rutas, PE arch, reglas de margen,
  validación de launch options, parse wikitext, máquina de estados del registry, diff de
  integridad, snapshot de capacidades

## 5c. Superficie UI para servicios headless + fuentes restantes (sesión "implementa todo")

Cierre de los gaps detectados en el inventario de proveedores: todo lo que era "librería sin
pantalla" ahora tiene superficie, y los dos gaps baratos del doc (carpeta local permanente,
SteamGridDB) quedaron implementados.

- **`GameInfoVm` ampliado** (sección "Game info" del flyout de Fixes): inyecta `IDialogService?`
  y añade `DepChecks` (DependencyDetector.Scan sobre el registry), `DiskFree`
  (DiskSpacePlanner.FreeFor sobre el installDir), `Profiles`/`ProfileName`/`SelectedProfile`
  (LaunchOptionManager CRUD + `BuildOptionString` para copiar). Comandos: `CheckDepsCommand`,
  `AddProfileCommand`, `DeleteProfileCommand`, `CopyProfileCommand` (ClipboardHelper).
  `Load()` firma intacta — las lecturas
  locales son síncronas (registry/fs, ms) y las remotas siguen quiet-null.
- **`LocalFolderService`** (`Infrastructure/Sources/`): el directorio local indexable permanente
  — `DataDir\sources\local\{appid}\` con `{appid}.zip` (bundle), `{appid}.lua`, `key.vdf` y
  `{depotid}_{manifestid}.manifest`. `HasGame` exige zip o lua (un .manifest suelto no cuenta:
  no es contenido instalable). `FindDepotManifest` con appid acota a una carpeta; sin appid
  escanea todas. `FetchAsync` copia a temp y aborta con `DownloadAbortedException` si está vacío.
  Es CÓDIGO, no pack: un pack descargado nunca gana acceso al filesystem. Prioridad conceptual:
  bytes locales > cualquier fuente de red.
- **Fila local en el picker**: `ManifestSourceSelector` gana param `ILocalFolderSource?` —
  `ResolveAsync` inserta la fila `local-files` (badge "local", `IsLocal: true`) tras las keyed
  y antes de las pack/built-in; `FastPickAsync` la elige de entrada cuando `HasGame`. En
  `AddViewModel` se excluye de `standardRows` y del gate de sign-in igual que `IsPack`.
  En `ManifestJobFactory` el dispatch por nombre `local-files` → `local.FetchAsync`.
- **`LocalFolderDepotSource`** (`IManifestSource`, Priority 1): `.manifest` sueltos del directorio
  local en la cadena de depots — justo tras depotcache(0), antes de packs(5). Appid del request,
  o `DepotAppIndex` si falta, o flat-scan como último recurso. Mismo gate que el resto:
  `ManifestJobFactory.IsSteamManifest` valida antes de `LuaInstaller.InstallManifestFile` — un
  fichero malo en la carpeta nunca envenena depotcache.
- **`ProviderFeedMonitor`** (`Infrastructure/Network/`): watches de los repos que la app descarga
  (DepotDownloaderMod, lancache-pics, Steamless, SteamAutoCrack, CloudRedirect) vía sus
  `releases.atom` de GitHub — `SyndicationFeedService` hace GET condicional ETag/Last-Modified
  (304 = gratis), `RefreshAsync` sondea en paralelo, cada repo muerto solo omite su fila.
  `SettingsViewModel` expone `ProviderFeeds` + `OpenFeedCommand`; la tarjeta "Provider health"
  de Settings gana bloque "source updates" con Hyperlinks a los releases.
- **`SteamGridDbService`**: API v2 keyed por el usuario (`Bearer`, slot `"steamgriddb"` en
  `IProviderSecrets.KeyFor` → `SettingsService.SteamGridDbApiKey`, DPAPI). `GetGridUrlAsync`
  resuelve appid→gameId (`/games/steam/{appid}`) → primer grid 600x900 (`/grids/game/{id}`),
  quiet-null en todo fallo. Sin clave NUNCA toca la red. `CoverCache` gana param opcional
  `fallbackUrlResolver` — tras fallar la URL primaria (o ser rechazada por placeholder), prueba
  SGDB antes de rendirse; cableado vía factory en `ServiceCollectionExtensions.AddCaching`.
  Sección propia en Settings (PasswordBox + Paste + Save/Clear + link a steamgriddb.com).
- **Resx**: +30 claves `GameInfo_*`/`Settings_*SteamGridDb*`/`Settings_Feeds_*` (800 total × 30
  idiomas); marca "SteamGridDB" pineada literal en ja/ko.
- **Tests**: +21 (`LocalFolderSourceTests.cs`) — LocalFolderService (HasGame/Find*/FetchAsync),
  fila local del selector (orden, FastPick, ausencia), `SyndicationFeedService.Parse`
  (Atom/RSS/garbage), `ProviderFeedMonitor.SourceUpdate.Display`, SGDB no-key + slot
  roundtrip, y `GameInfoVm` local (Load con/sin installDir, Save/DeleteProfile).

### 5c-bis. Segunda pasada de superficie (misma sesión)

Barrido de "servicios headless sin UI" → los cinco de §5b ya tenían superficie tras la primera
pasada; quedaban tres flecos del propio GameInfo que ahora también están:

- **Restore de saves con UI**: `SaveGameManager.RestoreAsync`/`ListBackups` existían sin
  superficie. `GameInfoVm` gana `Backups` (`BackupRow` con Display formateado) + `HasBackups` +
  `RestoreBackupCommand` — lista los zips de `DataDir\backups\{appid}\`, confirma vía
  `IDialogService.ConfirmAsync` (sobrescribe saves) y restaura en la primera carpeta descubierta
  (misma `Discover` que usa el backup). `BackupSavesAsync` refresca la lista tras crear.
- **Diff de integridad con detalle**: `DiffAsync` solo mostraba contadores. Ahora puebla
  `DiffDetails` (added/removed/modified con prefijo localizado, tope 60 + cola "…and N more")
  que se pinta en Consolas bajo el Status; se limpia en `Load` y tras snapshot.
- **Open save folder**: cada fila de `SavePaths` gana botón Open → `SteamService.ShowInExplorer`
  (el port sancionado — `Presentation_DoesNotStartProcesses` prohíbe `Process.Start` en VMs;
  la primera versión con `SystemTools.ExplorerExe` directo rompió ese gate de arquitectura).
- **Tests**: +3 (`Backup_Then_Restore_Roundtrips`, `Restore_DeclinedByDialog`,
  `Diff_PopulatesDetails`) — backup/restore vía convención `%LOCALAPPDATA%\{nombre-único}`
  (determinista, sin depender del PCGW remoto) y diff con tamaño distinto para esquivar el
  fast-path size+mtime. **820/820** total, i18n 800 claves × 30.

### 5d. Cierre de gaps del inventario (sesión "implementa todo esto")

Seis gaps listados; dos ya estaban hechos (carpeta local `sources\local\`, SteamGridDB), cuatro
resueltos así:

- **Archive.org — sin adapter, es una fuente pack más.** El item `manifest-hub-repo` de
  archive.org sirve el mismo árbol `branches/{appid}/` que los repos ManifestHub vía URLs
  plantilla: `https://archive.org/download/manifest-hub-repo/branches.zip/branches/{appid}/{appid}.lua`
  (sintaxis de path interno del zip — verificado en vivo: appid 730 devuelve lua real con depot
  keys; appid inexistente da 503, que `ExistsAsync` ya resuelve via ranged-GET→false).
  **Limitación verificada**: `branches.zip` NO contiene `.manifest` (los binarios no están
  archivados — los manifestids rotan), así que aporta solo una fila `luaFile`, la última del pack
  built-in (dominio de fallo distinto de GitHub, probada solo si los repos no responden).
  Cero código nuevo: `GithubProxy.Candidates` deja pasar hosts no-github directo y el formato de
  URL ya lo acepta `PackSource`. Documentado en `SOURCES.md`.
- **ManifestDeX — POST real + flags de password.** El CLI oficial declara `download-link` como
  **POST** (LuaTools usaba GET — bug latente) y la respuesta real es
  `{downloadUrl, isPasswordProtected, archivePassword}` (bypass solamente). `FetchFixAsync` ahora
  hace `PostJsonAsync`, `ParseLinkInfo` extrae los flags a `LinkInfo` (expuesta como
  `LastLinkInfo` diagnóstico, nada persiste — links de 30 min single-use), y un archive
  password-protected aborta con `DownloadAbortedException` ANTES de descargar (System.IO.
  Compression no puede abrirlo — fail-fast ahorra el payload inútil). Nueva clave
  `Sources_Err_ProtectedFix`.
- **Emulador Goldberg — vía payload de SteamAutoCrack.** gbe_fork/gse_fork standalone publican
  solo `.7z` (SafeExtractor es zip-only) y `inflation/goldberg_emulator` está archivado; la ruta
  honesta es el árbol `Goldberg/` que SAC ya bundlea (DLLs verificadas por hash en su ensure).
  `EmulatorService` (Infrastructure\Processes): localiza el payload en `SteamAutoCrackService.
  ToolDir`, por cada `steam_api(64).dll` del juego (recursive, incl. subcarpetas de engine) guarda
  el original UNA vez como `.dll.bak` (nunca se sobreescribe → el original real sobrevive a
  re-applies), copia el emu y escribe `steam_appid.txt` (Goldberg lo lee sin `steam_settings/`).
  `Revert` restaura los `.bak`; los `steam_appid.txt` quedan (inertes sin el emu — no podemos
  probar que los escribimos nosotros). Solo payloads `regular/` — `experimental/` es
  ColdClientLoader (necesita inyección de steamclient, otro mecanismo). UI: comandos
  `ApplyEmulator`/`RevertEmulator` en ManageView (flyout + menú contextual, confirm destructivo,
  toast con contadores). Tests: `EmulatorServiceTests` (+6) sobre temp dirs reales.
- **Documentado fuera de scope (con razón, no omisión)**: SteamKit2 nativo — el PackageReference
  existe pero CM/CDN/Guard en C# es un proyecto-enterprise redundante con DepotDownloaderMod que
  ya cubre la descarga real; gbe_fork/gse_fork standalone — assets `.7z`-only sin mirror zip;
  Unsteam — sin artefacto repo limpio (vive dentro de payloads online-fix); metadata
  issuedAt/expiresAt de links ManifestDeX — se mintean y consumen en la misma llamada, nada que
  persistir.
- **Tests**: +8 (`EmulatorServiceTests` ×6 + `ParseLinkInfo` ×2 en los tests de ManifestDex).
  **828/828** total, i18n 813 claves × 30.

### 5e. Descarga de depots nativa SteamKit2 (sesión "haz ese trabajo futuro")

El item "SteamKit2 nativo" del §5d se implementó completo: CM + CDN en proceso, sin el proceso
externo DepotDownloaderMod — nativo primero, fallback transparente.

- **`ISteamKitGateway`** (Infrastructure\Downloads, público para DI/factory): `EnsureSessionAsync`,
  `GetCdnServersAsync`, `GetManifestRequestCodeAsync`, `GetCdnAuthTokenAsync`,
  `DownloadManifestAsync`, `DownloadChunkAsync`, `TryGetDepotKeyHexAsync`.
- **`SteamKitSession`** (Network): `SteamClient` → `Connect` → `LogOnAnonymous` → pump de
  callbacks (`WaitForCallbackAsync` en loop con CTS). `GetServersForSteamPipe`,
  `GetManifestRequestCode`, `GetCDNAuthToken` vía `SteamContent`; `DownloadManifestAsync` /
  `DownloadChunkAsync` vía `SteamKit2.CDN.Client`; `TryGetDepotKeyHexAsync` cae a
  `SteamApps.GetDepotDecryptionKey` cuando la key no está en el keys file. Token CDN cacheado
  por (app,depot,host) y refrescado en `SteamKitWebRequestException` 403.
- **`SteamKitDepotDownloader`** (internal, testeable por la seam): `TryRunAsync` devuelve
  **`null` = el path nativo no pudo entregar → el caller cae a DepotDownloaderMod**; solo una
  asamblea completada devuelve `DepotRunResult`. El fallback cubre AMBAS etapas: stage-1
  (sesión/manifest/key) falla antes de tocar disco; stage-2 (assembly) falla tras escribir —
  en ese caso `touchedPaths` (todo archivo abierto para escritura, creado o preexistente) se
  borra con `DepotDownloaderService.TryDeleteCreatedFiles` antes de devolver null, así la
  herramienta externa nunca confía en contenido semiescrito. `AssembleDepotAsync` es el core:
  resume por manifest viejo (mismo FileHash+TotalSize → confiar; `-validate` o sin manifest
  viejo → Adler-32 seed-0 por chunk de lo ya en disco), `SafeChild` rechaza paths que
  escapan del out dir, **directorios padre creados bajo demanda** (los manifests omiten
  entradas `Directory`), pre-allocation + `RandomAccess.Write` posicional con pool de chunks,
  flags `Directory`/`Symlink`/`ReadOnly` respetados (links se saltan), `firstError` +
  `ExceptionDispatchInfo` preservan la causa raíz tras el fail-fast de `failCts`, y los
  catches de `OperationCanceledException` filtran `when (ct.IsCancellationRequested)` para
  no confundir los timeouts internos del CDN client (CTS propio, 10 s/60 s) con cancel de
  usuario. Progreso: fracción 0..1 + `DepotPhase` (Manifest/Validating/Downloading/Writing).
- **`ManifestJobFactory`**: ctor con `ISteamKitGateway?` opcional + `NativeDepots` lazy.
  `RunSingleDepotAsync` prueba `nd.TryRunAsync` **solo si `settings.UseSteamKitDepots`**;
  `null` → `EnsureDepotToolAsync` + `depotTool.RunAsync` (camino original intacto, mapeo de
  errores `"tool"`→`Depot_Err_Tool` preservado). `EnsureManifestAndKeyAsync` acepta la key CM
  como fallback cuando el keys file no la trae (`TryCmDepotKeyAsync`).
- **Settings**: toggle `UseSteamKitDepots` (AppSettings + SettingsService + Settings →
  Downloads, claves `Settings_NativeDepots`/`_Hint` ×30 idiomas).
- **DI**: `ISteamKitGateway`→`SteamKitSession`, `SteamKitDepotDownloader` registrados en
  `ServiceCollectionExtensions`.
- **Tests**: `SteamKitDepotDownloaderTests` (+12) — assembly core con gateway fake y temp dirs
  reales: offsets+progreso, resume por manifest viejo (trust path, 0 fetches), validate →
  refetch solo chunks corruptos, sin manifest → Adler-32 de todo, links/unsafe-paths/
  directorios/empty-files, cancel, parse de keys file, y el contrato `TryRunAsync`: sesión
  caída→null, sin manifestId→null, end-to-end ensambla. Ojo: los fixtures necesitan `ChunkID`
  de 20 bytes (ChunkIdComparer hace `BitConverter.ToInt32` → ≥4) y `CreationTime` válido
  (Serialize hace `DateTimeToUnixTime`). **850/850** total.
- **Verificación EN VIVO contra Steam real** (harness scratch + depot 440/Spacewar, gratis,
  manifest `1118032470228587934`, key anónima CM): `TryRunAsync` completo → **Ok en ~2.1 s**,
  los 7 archivos con tamaños y nombres decrypted correctos. La verificación cazó **3 bugs
  reales** que los tests de seam no podían ver:
  1. **Adler-32 con seed erróneo**: los checksums de chunk de Steam usan `a=b=0`
     (`DepotChunk.AdlerHash` → `Adler32.Calculate(0,…)`), NO el seed-1 de zlib — el verify
     de resume habría fallado el 100% de chunks válidos. Vector corregido: `adler32(
     "Wikipedia",0)=0x11DD0397` (zlib seed-1 daría 0x11E60398).
  2. **Timeouts internos CDN tratados como cancel de usuario**: `CDN.Client` lanza
     `OperationCanceledException` con su propio CTS (`RequestTimeout` 10 s / body 60 s) —
     los `catch(OCE){throw}` los abortaban en vez de hacer failover. Todos los catches OCE
     ahora filtran `when (ct.IsCancellationRequested)` (6 sitios en downloader+session).
  3. **Directorios padre no creados**: los manifests omiten entradas `Directory` —
     `DirectoryNotFoundException` en `tf\media\…`. `OpenPlanStream`/`EnsureEmptyFile` crean
     el padre bajo demanda.
  Además se corrigió el **enmascaramiento del error raíz**: `failCts.CancelAsync` ganaba la
  carrera al `ForEachAsync` y todo fallo salía como "A task was canceled" — ahora
  `firstError` (vía `ExceptionDispatchInfo`) preserva la excepción real, y el catch del
  worker envuelve todo el body (no solo fetch) para registrar fallos de `WriteChunk`.
- **Segunda verificación EN VIVO — depot grande + validate** (TF2 depot 232251, rama
  `public`, gid `405062544455734512`, ~585 MB): `TryRunAsync` → **Ok en 41.9 s**, 292
  archivos / 585.6 MB en disco; segunda pasada con `validate=true` → **Ok en 8.2 s**
  (Adler-32 seed-0 por chunk sobre todo lo ya escrito, cero refetch — resume path
  verificado en vivo). Esto cierra la objeción "solo un depot pequeño": multi-chunk,
  archivos grandes, paralelo CDN y validate/resume ejercitados contra Steam real.
  Depots shared (`FromAppId`), branches beta y keys de juegos de pago siguen cubiertos
  por tests de seam + el mismo `keysFile`/`ownerAppId` que recibe DepotDownloaderMod.
- **Disposición final (decisión, revisada tras verificación en vivo)**: `UseSteamKitDepots`
  default **ON**. La primera decisión (OFF opt-in) se tomó antes de ejercitar la ruta contra
  CM/CDN reales; tras el E2E en vivo exitoso los argumentos restantes no justificaban dejar
  código verificado muerto por defecto. La red de seguridad quedó completa: stage-1 Y stage-2
  caen a DepotDownloaderMod (stage-2 tras borrar los archivos tocados), la integridad de
  chunks está verificada por checksum en cada bloque, y el toggle permite forzar la
  herramienta externa si aparece un edge case real.

### 5f. steam_settings para Goldberg + veredicto Unsteam (sesión "trabajo futuro")

La integración profunda de Goldberg resultó más viable de lo estimado: SAC bundlea los DLLs
pero el `steam_settings/` real lo genera su `EMUGameInfo` desde appinfo — y esa appinfo la
sirve CM/PICS, que ya teníamos vía `SteamKitSession`. Se implementó el subconjunto honesto:

- **`ISteamKitGateway.GetAppInfoAsync(appId)`** → `SteamKit2.KeyValue?`: flujo PICS completo
  (`PICSGetAccessTokens` → `PICSGetProductInfo` metaDataOnly:false → `Apps[id].KeyValues`),
  `AsyncJobMultiple.ToTask().WaitAsync(ct)`, timeout 30 s propio. Null en cualquier fallo —
  es enriquecimiento, nunca error.
- **`GoldbergSettingsWriter`** (Infrastructure\Processes, estático + IFileSystem):
  `TryExtract(KeyValue)` aplana las secciones `common`/`extended`/`depots` a
  `AppInfo(Languages, DepotIds, DlcIds, Branches)` — languages solo con `supported=1/true`,
  depots solo hijos numéricos ("branches" es hermano, no depot), DLCs = `extended.listofdlc`
  csv ∪ `depots.*.dlcappid` deduplicado, branches con pwdrequired→protected. `Write` produce:
  `steam_appid.txt`, `configs.user.ini` (account_name=LuaTools, steamid fake fijo de SAC,
  language=mapeo cultura→nombre Goldberg — corregido el bug de SAC que mapeaba `de`→dutch,
  y `pt-br`→brazilian antes del wildcard `pt-*`), `configs.main.ini`, `configs.overlay.ini`,
  y solo con datos reales: `supported_languages.txt`, `depots.txt`, `branches.json` y
  `configs.app.ini` (`[app::dlcs] unlock_all=0` + `ID=name`, nombres vía `SteamAppListCache`,
  fallback "Unknown Steam app {id}" de SAC). **Sin appinfo NO se escribe configs.app.ini** —
  así Goldberg conserva su default `unlock_all=1` en vez de una lista DLC vacía que ocultaría
  todo. **Items/inventory y controller configs se implementaron en §5i** — items vía la
  misma clave `"steam-webapi"` (GetItemDefMeta→digest→GetItemDefArchive) y controller vía
  published-file keyless (PICS `config.steamcontrollerconfigdetails` →
  `GetPublishedFileDetails` POST sin key → VDF texto → `{preset}.txt`). Glyphs NO es gap:
  el emu nunca asigna `settings->glyphs_directory` en este release — los PNGs del ejemplo
  son assets no cableados (SAC tampoco los despliega).
  **Achievements sí se escriben desde §5h**: cuando la cadena de esquemas (Épica K) devuelve
  un schema `Complete`, `EmulatorService` añade `achievements.json` + `achievement_images/`
  a cada `steam_settings/` nuevo — el formato quedó verificado contra el ejemplo oficial de
  Goldberg, `achievements_gen.py` y el consumidor SAC (array de
  `{name,displayName,description,hidden,icon,icongray}`; stats.txt se omite porque la Web
  API no expone tipos de stat).
- **`EmulatorService`**: ctor +`ISteamKitGateway?`/`SteamAppListCache?` (DI ya los tenía
  registrados). `ApplyAsync` pide appinfo antes de `ApplyCore` (try/catch → null), ensure del
  app-list para nombres DLC. `ApplyCore` recoge los dirs de cada dll patcheada y escribe un
  `steam_settings/` por dir — **salta dirs que ya tienen steam_settings** (config del usuario
  o SAC previo nunca se pisa; misma regla que EMUApply). Fallos de escritura nunca tumban el
  apply. `steam_appid.txt` sigue yendo junto al dll (y dentro de steam_settings vía Write).
- **Tests**: `GoldbergSettingsWriterTests` (+6: extracción null/vacío/full, write completo,
  subconjunto sin appinfo, configs.app.ini solo con DLCs, LanguageName en set conocido) +
  `EmulatorServiceTests` (+2: steam_settings por dir de dll, preserva dir pre-existente).
  **850/850** total.
- **Veredicto final Unsteam**: fuera de scope, ahora con evidencia. Es binario cerrado
  (`unsteam_loader_x64.exe`+`unsteam_x64.dll`) distribuido solo vía cs.rin.ru con login —
  sin repo limpio que empaquetar (el GitHub `jiang0681/unsteam` es un tutorial, no la tool).
  Además su modelo es incompatible con el nuestro: emula bajo Spacewar/appid 480 **con el
  cliente Steam real logueado** y solo multiplayer entre copias parcheadas — no es un
  emulador offline como Goldberg. Nuestro `configs.app.ini`/`supported_languages.txt` cubre
  el mismo surface de config para el camino que sí funciona.

### 5g. "Supera esos límites, investiga" — veredictos con evidencia (sesión "supera esos límites")

Cada limitación conocida se investigó en vivo; el resultado es una mezcla de fixes reales y
veredictos de "no hay vía" documentados con la prueba:

- **Goldberg achievements/stats/items/inventory → NO HAY VÍA keyless (verificado, agotado)**:
  `ISteamUserStats/GetSchemaForGame/v2/` exige `key` (probado: "Required parameter 'key' is
  missing"); `stats.luastools.xyz/{appid}` solo sirve el steamid numérico (`/schema`,
  `/achievements`, `/stats`, `/full` → todos 404); appinfo PICS solo trae `ufs` (cuotas de
  cloud, no schema); `UserNews.GetUserNews` (CM, sirve `achievement_display_data` con
  name/display_name/description/icon/hidden — la schema completa) → **AccessDenied en sesión
  anónima con los 12 filterflags**; `appdetails?filters=achievements` → solo 10 `highlighted`
  de 520 (`total` sí, schema no); `GetGlobalAchievementPercentagesForApp` → nombres API + %
  sin display data; steamcommunity achievements → SSR shell sin datos (login-gated).
  La decisión de §5f se mantiene para el camino keyless — es límite de plataforma, no gap
  nuestro. La vía keyed quedó cerrada del todo en §5i: el slot `"steam-webapi"` tiene UI en
  Settings, el provider pasa `l=` y hay cache por idioma, y la misma clave alimenta
  achievements + inventario (`GetItemDefMeta`→`GetItemDefArchive`). Controller configs ni
  siquiera la piden (published-file keyless). Vías externas que seguirían sumando: endpoint
  `/schema/{appid}` en el backend luatools (source no está en el workspace).
- **SteamKit nativo en depot grande → VERIFICADO** (§5e): TF2 depot 232251 public, 585 MB,
  292 archivos → Ok 41.9 s; `validate=true` → Ok 8.2 s con Adler-32 por chunk sobre todo lo
  escrito. Resume/validate/path-nativo ya no son "solo seam tests".
- **gbe_fork/gse_fork `.7z` → IMPLEMENTADO** (sesión "elimina toda la deuda"): SharpCompress
  0.50.11 (CPM, no latest — 0.50.12 tenía <7 días) + `SafeExtractor.ExtractArchiveAsync` /
  `ExtractArchiveStagedAsync` con dispatch `.zip`/`.7z` y los MISMOS límites (entries, ratio,
  bytes, path-depth, nested, reserved-names). Detalle real: 7z reporta `CompressedSize=0` por
  entry → el ratio check es **archive-level** (`TotalUncompressedSize` vs bytes en disco,
  antes de escribir nada); per-entry `CompressedSize` se conserva por si un formato sí lo
  reporta. Encrypted/symlinks se rechazan/saltan. `LuaInstaller.InstallArchive` +
  `AppIdForArchive` aceptan `.7z` en drops de usuario y payloads (entries → `Func<Stream>`
  compartido zip/7z); los 4 call sites de herramientas usan `ExtractArchiveStagedAsync`.
  gbe_fork standalone sigue sin fuente wireada — lo que se eliminó es la brecha de formato.
- **Archive.org `.manifest` → GAP DISUELTO**: el path nativo obtiene manifests en vivo vía
  PICS→CDN (cualquier gid histórico); los `IManifestSource` existentes (API/pack/local/DD-cache)
  cubren el resto. Archive.org queda en su rol diseñado: `luaFile` (depot keys).
- **RES-002 dominio hardcodeado → HECHO (lado DLL)**: BetterSteamTools ahora tiene knobs en
  `opensteamtool.toml` — `[manifest] archive_url` (base del archive binario, ManifestCache)
  y `[stats] url_template` (debe contener `{appid}`, StatsClient; malformado → warn + default).
  Ya eran configurables: `[donate] url` (ManifestDonor), `[remote] url_template` +
  mirror-chain (RemoteToml/Mirror), `OST_TOKEER_URL` (TokeerBridge, cmake). Defaults
  intactos — comportamiento idéntico sin config.

### 5h. Contrato único de extracción + cadena de esquemas Goldberg (épica "elimina toda la deuda", 2ª parte)

La primera pasada (5g) añadió `.7z` con dispatch por extensión; esta épica eliminó la
duplicidad por completo — **ADR-0015** y **ADR-0016** son el registro formal.

- **`ArchiveReader`** (`Infrastructure/FileSystem`) es la única puerta que interpreta
  contenedores: SharpCompress unificado para zip+7z, formato detectado por **magic bytes**
  (no extensión — un `.zip` con datos 7z es `extract.format-mismatch`, no un caso borde).
  Expone `ArchiveEntryDescriptor` (path, tamaños declarados, flags cifrado/enlace,
  `OpenStream` single-use); ningún consumidor toca `ZipArchive`/`SharpCompress`.
- **`SafeExtractor` reescrito**: pipeline único validación→escritura para ambos formatos.
  Fase A valida TODAS las entradas antes de escribir (traversal, absolutas/UNC, `:` =
  drive **y** ADS, control chars, device names, trailing dot/space, profundidad/longitud,
  colisiones normalizadas — duplicados, case-variants NTFS, `a//b`≡`a/b`). Fase B cuenta
  bytes REALES en streaming: size-mismatch si el archive miente, caps re-evaluados en vivo,
  `EnsureNoReparsePoint` anti-junction, preflight de espacio libre +5 %. Errores tipados
  `extract.*` (25 códigos estables). `ExtractLimits` → **`ExtractionPolicy`** con presets
  Default/UserSupplied/InternalPayload.
- **Staged commit real**: `ExtractArchiveStagedAsync` extrae a `*.staging-*` (marker
  `.luatools-op` pid+ticks), commit por rename same-volume con backup `*.backup-*` +
  **rollback completo** ante fallo mid-commit; lock por destino serializa installs
  paralelos al mismo target; sweeper de staging huérfanos (marker de pid muerto o >24 h
  sin marker); backups NUNCA se auto-borran (pueden ser la única copia).
- **Consumidores migrados** (9): `LuaInstaller`, `ManifestJobFactory` (Denuvo),
  `SaveGameManager`, `UnlockerService`, `ApiManifestSource`, `ManifestFile.Unwrap`,
  `DropInstallViewModel`, `AddViewModel`, `IsInstallable` (+`.7z` en drops/payloads).
  `ArchiveEntryIO.CopyBounded/CopyToFile` = copia acotada para entries sueltas con la
  misma honestidad declared-vs-actual. Restos de `ZipArchive`/`ZipFile` en src son solo
  **creación propia** (diagnósticos, backup de savegames) — gateado por test.
- **Gate arquitectónico** `Archive_Reads_Go_Through_ArchiveReader_Only`: tokens
  SharpCompress confinados a `ArchiveReader.cs`; APIs de lectura
  (`ZipArchiveMode.Read`/`OpenRead`/`ExtractToDirectory`/`ZipArchiveEntry`/`ExtractToFile`)
  baneadas en todo `src/`; `new ZipArchive(` solo con `Create` explícito.
- **Tests adversariales** (`SafeExtractorAdversarialTests`, 59): matriz
  `ValidateEntryPath` con códigos estables, format-mismatch ambas direcciones, corruptos
  (vacío/truncado/texto-firmado), ADS/trailing-dot/device-names/UNC, colisiones
  exactas/case/normalizadas zip+7z, rollback mid-commit, cancelación pre-cancelada,
  staged concurrente mismo destino, orphan sweep (pid vivo/muerto/sin marker), junction
  en destino, stats del `ExtractionResult`, `Policy.Validate`.
- **Épica K — cadena de esquemas Goldberg** (`IGoldbergSchemaProvider` +
  `GoldbergSchemaService` + 4 providers en `Infrastructure/Goldberg`): orden contractual
  **cache → backend → webapi → manual**, primer `Complete` gana; `StaleSchema` = fallback
  offline marcado. `BackendSchemaProvider` pega a `/api/schema?appid=` del backend —
  **dependencia externa honesta: el endpoint es contrato, no garantía** (404 →
  `UnavailableBackendMissing`). `SteamWebApiSchemaProvider` usa la clave del usuario en el
  slot `"steam-webapi"` (`RequiresCredentials`; sin clave ni llama). `ManualSchemaProvider`
  lee `{DataDir}\goldberg-schemas\manual\{appid}.json` — con vía UI: el comando
  `ImportSchema` del tile (Manage, junto a Apply/Revert emulator) abre un file-picker,
  `GoldbergSchemaImporter` valida con el mismo `GoldbergSchemaValidator` y escribe el
  archivo; ya no hace falta conocer la carpeta. `GoldbergSchemaValidator` = puerta
  estructural superficial (achievements/stats/available_game_stats|availableGameStats/
  schema-wrapper); `InvalidSchema` nunca rellena parcial. Estados nuevos:
  `UnavailableNotFound`, `UnavailableUpstreamError`. DI: `AddGoldbergSchema()` en
  App.xaml.cs.
- **Consumidor cableado (misma sesión, cierre de la nota "sin consumidor")**:
  `EmulatorService` recibe `GoldbergSchemaService?` por ctor (DI lo inyecta; los tests lo
  omiten). `ApplyAsync` → `TryGetSchemaJsonAsync` (Complete-only, miss = silencio) →
  `GoldbergSchemaParser.TryParse` → `PlanIconFiles` (url→filename determinista, dedupe +
  sufijo anti-colisión) → `GoldbergSchemaIcons.StageAsync` descarga a temp
  (`AppHttp.CreateSecure`, 8 paralelo, `.part`+rename, fallo = icono vacío) → `ApplyCore`
  escribe por dir `GoldbergSchemaFiles.Write`: **`achievements.json` en forma array**
  `{name,displayName,description,hidden:int,icon,icongray}` — la forma que emiten el
  ejemplo oficial, `achievements_gen.py` y SAC — + copia de `achievement_images/`.
  Parser tolera array/objeto-keyed, `hidden` bool|num|str, texto localizado
  (lang→english→first→token, orden del propio emu). **`stats.txt` NO se escribe**:
  la Web API no expone tipo de stat (int/float/avgrate solo en el VDF binario
  inalcanzable) — adivinar puede corromper stats float; la ausencia de Goldberg es el
  default seguro (ídem SAC, cuyo stats.json el emu ni lee). Iconos sin descargar →
  campo `""` (imagen en blanco, nunca ruta colgada). **Bug corregido en el camino**:
  `Canonicalize` esperaba `response.game.available_game_stats` pero la API real devuelve
  `{game:{availableGameStats:{…}}}` — ahora navega la forma real y tolera las variantes.
  Tests: +30 `GoldbergSchemaFilesTests` +3 `EmulatorServiceTests` +2 WebApi. **1014/1014**.
- **Verificación**: build 0 warnings/0 errores; **928/928 → 970/970 tests** (59
  adversariales + 1 gate + 42 schema).

### 5i. Cierre de gaps Goldberg — `l=`, items, controller y UI de la clave (sesión "no quiero gaps")

Los tres "honest gaps" restantes se cerraron todos; la investigación previa contra el
fuente de SAC (`EMUGameInfo.cs`) y del emu (gbe_fork) fijó formatos y endpoints reales:

- **`l=` + cache por idioma**: `GoldbergLanguage` (nuevo, `Infrastructure/Goldberg`)
  extrae el mapa cultura→idioma-Goldberg que `GoldbergSettingsWriter.LanguageName()` ya
  tenía inline. `GoldbergSchemaCache.PathFor(appId, language)` → `{appid}.{lang}.schema.json`
  — el cache local ya no mezcla schemas en inglés con pedidos localizados.
  `SteamWebApiSchemaProvider` construye `GetSchemaForGame/v2/?l={lang}&key=…&appid=…`
  (parámetro verificado en SAC: `EMUConfigs.Language`); backend/manual ignoran idioma.
  Tests: aislamiento por idioma + assert de la URL con `l=`.
- **Items/inventory** (`IGoldbergInventoryProvider` + `SteamWebApiInventoryProvider` +
  `GoldbergInventoryFiles`): dos endpoints con la MISMA clave `"steam-webapi"` —
  `IInventoryService/GetItemDefMeta/v1?key=&appid=` → `response.digest` (403 sin key,
  verificado) → `IGameInventory/GetItemDefArchive/v0001?appid=&digest=` → array de defs.
  `Canonicalize` reduce a `{itemdefid: {prop: "valor"}}` todo-stringificado (números con
  literal invariante, bools "true"/"false") — la forma que `defined_items` consume.
  `GoldbergInventoryFiles.Write` emite `items.json` (defs — que el emu usa TAMBIÉN como
  user_items: cada def = 1 item vía los defaults de `value("definition",itemId)`/
  `value("quantity",1)`, verificado en `steam_inventory.cpp` de gbe_fork) +
  `default_items.json` en el formato documentado del release
  `{itemId:{definition,quantity:1}}` — fallback que solo se lee si items.json falta.
  Provider único (no cadena): null en cada miss esperado — enrichments, nunca error.
- **Controller configs keyless total** (`GoldbergControllerConfig` +
  `GoldbergControllerVdf`): cero credenciales. PICS appinfo `config.
  steamcontrollerconfigdetails` (ya llega por `GetAppInfoAsync`, `metaDataOnly:false`)
  → selección SAC fiel (child con `enabled_branches`∋"default" + `controller_type` en el
  orden de preferencia xbox360→xboxone→steamcontroller_gordon→ps4→ps5→switch_pro→
  neptune) → `ISteamRemoteStorage/GetPublishedFileDetails/v1/` POST **sin key**
  (verificado en vivo: devuelve `file_url` en cdn.steamusercontent.com) → descarga VDF
  **texto** (cap 8 MB) → `GoldbergControllerVdf.ConvertPresets`, port fiel de
  `SaveControllerVdfObj`/`AddInputBindings` de SAC: presets que nombran una categoría de
  `actions` (o "default") caminan sus `group_source_bindings` activos; keymaps digitales/
  joystick/triggers, modos `trigger`/`joystick_move`/`dpad`, branches "gameactions"→
  binding pelado vs "inputs"→keymap (o forzado), duplicados VDF→arrays, bindings
  ordenados. `Write` sanitiza nombres de preset (SAC los escribe crudos — un VDF hostil
  podría path-traverse; no heredamos eso). **Verificado contra el VDF real de TF2**
  (3262 líneas, descargado del CDN): produce FPSControls/MenuControls/SpectatorControls/
  InGameHUDControls con bindings correctos (`jump=A`, `menu_up=DLJOYUP`).
- **UI de la clave** (`"steam-webapi"`): `SettingsService.SteamWebApiKey` (slot
  `_creds`, write-through DPAPI — el provider ya lo leía vía `KeyFor`); sección nueva en
  Settings tras SteamGridDB con el patrón PasswordBox+Paste+Save/Clear+link a
  steamcommunity.com/dev/apikey; 7 claves resx ×30 satélites vía fill-translations.py;
  `AppConfig.SteamWebApiKeyPageUrl`. ViewModel: `SaveSteamWebApiKey`/
  `ClearSteamWebApiKey`/`PasteSteamWebApiKey`/`OpenSteamWebApi`.
- **Glyphs — veredicto, no gap**: `settings->glyphs_directory` queda `""` en TODO el
  fuente de gbe_fork (nunca se asigna) → `dir + "button_a.png"` resuelve a ruta relativa
  muerta; los 25 PNGs de `controller.EXAMPLE/glyphs/` son material de ejemplo que el emu
  no busca en `steam_settings/`. SAC tampoco los despliega. No hay nada real que portar.
- **Tests**: +12 `GoldbergControllerTests` (selección pfid, VDF→txt por modos, fetch
  keyless, sanitización) +9 `GoldbergInventoryTests` (flujo digest→archive, canonicalize,
  writer) +3 `EmulatorServiceTests` (items pair, presets, null-enrichment) +1 settings
  roundtrip + los de idioma/`l=` de la primera parte. **1039/1039**, build 0/0.

## 6. EL PROBLEMA a investigar

**Objetivo del usuario**: que la app deje de depender de la infraestructura de lua.tools, que es
cerrada y cuota-limitada. Estado tras esta sesión: el sign-in solo se justifica por el slot `fix`
de denuvo y los residuos documentados abajo; todo lo demás degrada en vez de romper. Quedan:

1. **`/api/denuvo/download` slot `fix`** — signed R2 URL + cuenta. El contenido está exclusivamente
   en su R2 privado: no espejable externamente. Mitigado ya en tres vías reales: **Ryuu fixes**
   (catálogo keyless + descarga con la misma `X-Auth-Key` ~50/día), **ManifestDeX Pro** (bypass y
   online-fix con `X-Manifestdex-Key`), e **importación manual** (`CreateFixImportJob`) para zips de
   cualquier origen. El sign-in deja de ser necesario para quien tenga clave Ryuu o ManifestDeX.
2. **DLC unlocks con depots propios fuera de packs** — un DLC cuyas depot keys no estén en ninguna
   fuente `luaFile` ni en ManifestHub sigue cayendo a `/api/dlc/generate` (las keys no son
   públicas; cobertura limitada honesta). Se cierra a medida que los packs cubran más DLCs.
3. **`/check_apis` como señal de disponibilidad** — las filas proxy (Luie/Skyflare) y la propia fila
   Ryuu solo aparecen si ese backend las reporta. Packs, Hubcap y ManiLuaHub se sondean solos y no
   lo necesitan. Si muere: esas filas desaparecen, el resto funciona.
4. **`user_downloads`/`supporter-status`** — sustituidos funcionalmente (contador local + solo-con-
   sesión); siguen existiendo como features de cuenta pero ya no bloquean nada.
5. **Backend propio completo** — reconstruir un servidor compatible con el contrato de
   `LuaToolsApiClient` ya solo necesitaría: `manifest/download`, `check_apis`, `dlc/generate`,
   `denuvo/*`. `user_downloads`, `dlc/info` y la auth son prescindibles si la app adopta packs como
   camino principal (Supabase Auth quedaría confinada al slot fix).

En resumen: la independencia está a un solo payload de distancia — los binarios del fix denuvo.
