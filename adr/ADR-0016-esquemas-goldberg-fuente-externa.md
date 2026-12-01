# ADR-0016. Esquemas Goldberg: cadena de proveedores con ausencia tipada

**Estado:** aceptada · **Fecha:** implementado en
`Application/Abstractions/IGoldbergSchemaProvider.cs`,
`Application/Goldberg/GoldbergSchemaService.cs`,
`Infrastructure/Goldberg/*`

## Contexto

§5f/§5g de CONTEXT.md documentan la evidencia: los achievements/stats de
Goldberg **no tienen vía keyless** — `GetSchemaForGame` exige `key`, las
alternativas CM/PICS/appdetails están verificadamente cerradas. Aun así el
diseño anterior trataba la ausencia como un bool ambiguo ("schemaAvailable")
y mezclaba "no hay datos" con "no se pudo consultar". La épica pedía:
contrato tipado, proveedores ordenados, y documentación honesta de la
dependencia externa — sin prometer un endpoint que no existe.

## Decisión

**Cadena de proveedores con resultado tipado.**

- `IGoldbergSchemaProvider` (puerto, Application.Abstractions) devuelve
  `GoldbergSchemaResult` — `Status` (`GoldbergSchemaStatus`) + `SchemaJson` +
  `Source` + `FetchedUtc` + `Complete`. `Complete` es el ÚNICO campo que
  autoriza a decir "hay schema"; un payload parcial reporta
  `UnavailableIncompleteSource`, nunca un merge que finja totalidad.
- Orden contractual (fijado en el doc del puerto y forzado por
  `GoldbergSchemaService.Rank`, no por orden de registro DI):
  **cache → backend → webapi → manual**. Gana el primero `Complete`.
  `StaleSchema` es payload completo pero viejo: nunca gana directo, pero es
  el fallback offline — un cache de hace 60 días sigue siendo mejor que nada
  y llega marcado como stale.
- Proveedores (`Infrastructure/Goldberg`):
  - `LocalSchemaCacheProvider` — `{DataDir}\goldberg-schemas\{appid}.schema.json`,
    envelope `{fetchedUtc, schemaJson}` con TTL 30 días. Fresco →
    `AvailableFromLocalCache`; viejo → `StaleSchema`; ausente/corrupto →
    `UnavailableNotFound` (auto-sanación: el próximo write lo reescribe).
  - `BackendSchemaProvider` — `GET {ApiBaseUrl}/api/schema?appid=`.
    **Dependencia externa honesta**: el endpoint es un CONTRATO, no una
    garantía — el backend vive en otro repo y puede no existir. 404 →
    `UnavailableBackendMissing`; 401/403 → `UnavailableAccessDenied`;
    5xx → `UnavailableUpstreamError`; transporte → `UnavailableNoCredentials`
    (estado offline designado). Acepta schema bare o envelope
    `{schema, fetchedUtc}` (contrato provisional, congelado aquí hasta que el
    backend publique el suyo). Éxito → write-through al cache.
  - `SteamWebApiSchemaProvider` — `ISteamUserStats/GetSchemaForGame/v2` con
    clave del usuario en el slot `"steam-webapi"` de `IProviderSecrets`
    (`RequiresCredentials=true` — la UI puede pedirla). Sin clave →
    `UnavailableNoCredentials` sin tocar la red. La respuesta real
    `{game:{availableGameStats:{achievements,stats}}}` (camelCase, sin wrapper
    `response` — verificado contra docs de Steam y el consumidor SAC) se
    canonicaliza a `{achievements, stats}` antes de cachear; se toleran las
    grafías `available_game_stats`/`response.game` para mirrors y replays
    manuales. Juego sin stats o con ambas colecciones vacías →
    `UnavailableNotFound` (respuesta válida, no error).
  - `ManualSchemaProvider` — `{DataDir}\goldberg-schemas\manual\{appid}.json`:
    el usuario suelta el JSON (schema bare o respuesta cruda de la Web API —
    ambos pasan el validador). `fetchedUtc` = mtime del archivo.
- `GoldbergSchemaValidator` — puerta estructural superficial a propósito:
  reconoce `achievements`/`stats` (shape archivo Goldberg),
  `available_game_stats`/`availableGameStats` (envelope API en
  root/game/response.game) o wrapper `{schema:…}`. NO valida campos — eso es
  trabajo del consumidor (`GoldbergSchemaParser`). JSON truncado, arrays,
  HTML de error → `InvalidSchema`.
- Cuando todos fallan, el composite reporta el miss más accionable:
  `AccessDenied` (arregla la clave) > `InvalidSchema` > `BackendMissing` >
  `UpstreamError` > `NoCredentials` > `NotFound`.

## Consecuencias

- Positivo: la ausencia deja de ser ambigua — cada motivo tiene estado y el
  llamador decide (reintentar / pedir credenciales / aceptar modo degradado);
  el cache hace el sistema offline-friendly por construcción; la clave Web
  API nunca vive en código ni packs (slot DPAPI existente).
- Honesto: el endpoint `/api/schema` del backend **no existe hoy** — el
  provider lo trata como dependencia externa declarada (404 →
  `UnavailableBackendMissing`), no como feature disponible. Ídem la clave
  Steam: sin ella configurada el provider ni siquiera llama.
- Coste: un validador superficial puede dejar pasar schemas estructuralmente
  válidos pero semánticamente pobres — aceptado: la validación profunda es
  responsabilidad del escritor, y un schema "pobre" sigue siendo un schema
  real, no uno inventado.
- Consumidor (implementado tras el ADR): `EmulatorService.ApplyAsync` llama a
  la cadena; un `Complete` baja los iconos a un staging temporal
  (`AppHttp.CreateSecure`, best-effort, `.part`+rename) y `ApplyCore` escribe
  `achievements.json` + `achievement_images/` en cada `steam_settings/` nuevo
  vía `GoldbergSchemaParser`/`GoldbergSchemaFiles`. `stats.txt` queda
  deliberadamente fuera: la Web API no expone el tipo de stat
  (int/float/avgrate vive en el VDF inalcanzable) y un tipo adivinado puede
  corromper juegos que escriben float — la ausencia de Goldberg ("stat no
  existe hasta que el juego la escribe") es el default seguro. Ídem la nota
  de §5f: achievements ya no se omiten — se escriben cuando hay schema real.

## Addendum (sesión "no quiero gaps")

La cadena quedó completamente cableada y el slot `"steam-webapi"` tiene UI:
`SteamWebApiSchemaProvider` envía `l=` (idioma de UI → nombre Goldberg) y el
cache es por idioma (`{appid}.{lang}.schema.json`). El mismo slot alimenta
`SteamWebApiInventoryProvider` (`GetItemDefMeta`→digest→`GetItemDefArchive`)
→ `items.json`+`default_items.json`, y `GoldbergControllerConfig` resuelve
controller configs sin credencial alguna (published-file keyless + VDF→txt).
`SettingsService.SteamWebApiKey` + sección en Settings completan la superficie.
Los glyphs del ejemplo no se portan: `glyphs_directory` nunca se asigna en el
emu — assets no cableados, no una fuente faltante.
