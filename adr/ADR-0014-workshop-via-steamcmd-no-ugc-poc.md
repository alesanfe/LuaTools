# ADR-0014. Workshop completo vía SteamCMD; se descarta el PoC de observación UGC

**Estado:** deprecada — el feature Mods (y con él `SteamCmdWorkshopProvider`)
se eliminó completo; el razonamiento de la decisión sigue en el documento
como registro. **Fecha:** decisión registrada tras implementar
`SteamCmdWorkshopProvider` (ya no existe)

## Contexto

MOD-UGC-001 proponía una prueba de concepto para que BetterSteamTools
observara el estado de elementos UGC dentro del cliente de Steam
(suscripciones, estados de descarga) usando las interfaces internas del
cliente. El objetivo era cubrir el hueco que deja la API pública del
Workshop: items sin `file_url` (juegos que requieren propiedad verificada).

La propia tarea define criterios de abandono objetivos — entre ellos:

- «No ofrece una ventaja clara frente a SteamCMD.»
- «No puede probarse de manera estable en CI.»
- «Steam actualiza las interfaces con una frecuencia inasumible.»

## Decisión

Se cumple el primer criterio de abandono: la vía autorizada elegida es
**SteamCMD** (`SteamCmdWorkshopProvider`), no la observación UGC.

Razones:

1. **Cobertura equivalente.** SteamCMD con login anónimo descarga cualquier
   item público del Workshop que `GetPublishedFileDetails` identifique —
   incluidos los que carecen de `file_url` en la API web, que era el hueco
   que el PoC pretendía cubrir.
2. **Sin pattern scanning.** Observar UGC exige enganchar interfaces internas
   del cliente de Steam (`ISteamUGC`/callbacks), cuyos vtables cambian con
   las actualizaciones del cliente — el riesgo de romper Steam del usuario
   es real y permanente, no un coste único.
3. **Testeable.** `SteamCmdWorkshopProvider` corre en CI con un proceso
   hijo real o mockeado; un hook en el cliente de Steam no.
4. **Autorizado y acotado.** SteamCMD es la herramienta oficial de Valve
   para este propósito; respeta propiedad/licencia igual que el PoC se
   proponía, sin interceptar ni alterar respuestas.

Lo que NO se hace y queda explícitamente descartado: pattern scans de
interfaces UGC, hooks en `steamclient.dll`, o cualquier observación del
estado de suscripciones dentro del cliente Steam. Si Steam elimina el
acceso anónimo de SteamCMD, la vía de caída es la API web + mirrors ya
existentes en `ManifestFetchChain`, no el hooking.

## Consecuencias

- El proveedor SteamCMD vive detrás de `IModProvider`; si Valve endurece su
  acceso, se sustituye una clase, no la arquitectura.
- La lista de tareas de MOD-UGC-001 (documentar interfaces, prototipo
  aislado, feature flag) deja de aplicar — la decisión reemplaza al PoC.
