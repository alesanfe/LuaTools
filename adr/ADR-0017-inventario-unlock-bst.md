# ADR-0017 — Inventario BST→LuaTools y puerta de gobernanza (LT-UNLOCK-001/014/016)

## Estado

Aceptado como marco. Todas las capacidades de la épica LT-UNLOCK quedan
registradas como features reales con estado explícito; las capacidades
activas permanecen **bloqueadas** hasta superar individualmente la puerta
de LT-UNLOCK-016. Nada se elimina del roadmap.

## 1. Inventario de capacidades BST (LT-UNLOCK-001)

Origen: `BetterSteamTools/src` (fork alesanfe, merge upstream v1.1.1).

| Capacidad BST | Ref. de código | Clase | Estado en LuaTools |
|---|---|---|---|
| `addappid(id[,flag,"key"])` | `Utils/Config/LuaConfig.cpp` §Lua | aplicación | **Ejecutable** (soporte completo) |
| `setManifestid(depot,"gid"[,size])` | `LuaConfig.cpp` §Lua | aplicación | **Ejecutable** (pins + tamaños) |
| `addtoken(appid,"token")` | `LuaConfig.cpp:260` | aplicación | Reconocida en parser; sin aplicación |
| `pinapp(id)` | `LuaConfig.cpp` §Lua | aplicación | Obsoleta en BST (README: ya no soportada) |
| `setAppTicket(appid,"hex")` | `LuaConfig.cpp` + `Utils/Tickets/AppTicket.cpp` | escritura cred-store | **Reconocida+conservada, aplicación bloqueada** |
| `setETicket(appid,"hex")` | `Utils/Tickets/AppTicket.cpp (WriteEncryptedTicket)` | escritura cred-store | Reconocida+conservada, aplicación bloqueada |
| `setETicketUrl(url)` | `LuaConfig.cpp:341` | configuración endpoint | Reconocida+conservada |
| `setlegacycdkey(appid,"KEY")` | `LuaConfig.cpp:292` + `LuaConfig.cpp:292 (lua_setlegacycdkey)` | respuesta legacy key | Reconocida+conservada, aplicación bloqueada |
| `setStat(appid,"steamid")` | `LuaConfig.cpp` + API stats.luastools.xyz | configuración | Reconocida+conservada |
| Ticket forge SteamStub (off-by-four) | `Utils/Tickets/AppTicket.cpp (IsUsableForgeSourceTicket, off-by-four)` | ejecución | Bloqueada (puerta LT-UNLOCK-016) |
| `extract_tickets` (tool) | `tools/extract_tickets/extract_tickets.cpp` | extracción | Bloqueada (puerta) — usa steamclient64 del host |
| `[[inject]]` entries toml | `opensteamtool.example.toml` | inyección proceso | Bloqueada — inyección DLL en juegos |
| Family sharing bypass | `Hook/Hooks_Package.cpp` | ejecución | Bloqueada (puerta) |
| `-onlinefix` / `-realappid` | `Hook/Hooks_IPC.cpp`, `dllmain.h` | ejecución | Bloqueada (puerta) |
| Donación de claves (`[donate]`) | `LuaConfig.cpp` + config toml | red opt-in | Equivalente ya existente (PRIVACY.md) |
| Stats API fallback | `LuaConfig.cpp` `[stats]` | red | Reconocida — solo lectura del dominio |

Clasificación aplicada (LT-LUA-003 corregida): Admitida y ejecutable /
Reconocida y editable / Reconocida y conservada / Feature bloqueada /
Desconocida / No compatible — codificada en `Domain/Lua/LuaFunctionState`.

## 2. Modelo de permisos (LT-UNLOCK-014)

Niveles crecientes, cada uno con confirmación propia; ninguno hereda al
siguiente: `Inspeccion < EdicionLocal < Importacion < Exportacion <
Extraccion < Aplicacion < ModificacionExterna < Red`.
Implementado en `Domain/Lua/UnlockPermission.cs`. Reglas:

- Inspección jamás concede escritura.
- Una confirmación genérica no autoriza todas las operaciones: cada nivel
  muestra origen, destino y archivos afectados.
- Las confirmaciones nunca contienen material sensible completo.

## 3. Puerta formal de desbloqueo (LT-UNLOCK-016)

Una feature solo pasa a implementación activa con, por feature (no por
épica): caso de uso autorizado documentado · threat model · revisión de
privacidad · revisión de seguridad · revisión legal cuando corresponda ·
diseño técnico · tests con material sintético · plan de rollback ·
feature flag · telemetría segura o decisión de no recopilarla ·
aprobación de producto · actualización de este ADR.

Toda aprobación queda versionada. Rechazar temporalmente no elimina la
issue. "BST ya lo tiene" nunca es argumento suficiente.

## Consecuencias

- `LuaContents` gana `RestrictedCalls`/`UnknownCalls`: las instrucciones
  de la épica son visibles en UI como restringidas en lugar de invisibles.
- `LuaEditor` ya preserva líneas desconocidas por construcción (edición
  línea-a-línea); LT-UNLOCK-011 lo certifica con golden-file tests.
- Feature flags `Unlock.*` y `Lua.*` (LT-UNLOCK-013) viven en AppSettings,
  default-off; compilación no las puede saltar.
