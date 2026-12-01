# ADR-0003. Extracción segura y rollback de instalaciones

**Estado:** aceptada · **Fecha:** implementado en `Services/SafeExtractor.cs`
(el contrato de instalación de mods referenciado aquí ya no existe — feature
eliminado, ver CONTEXT.md §5)

> **Actualización (ADR-0015):** la parte de extracción fue reemplazada por el
> contrato único zip+7z — `ArchiveReader` + `SafeExtractor` en
> `Infrastructure/FileSystem/`, `ExtractLimits` → `ExtractionPolicy`, staged
> commit con backup/rollback real y detección por magic bytes. El estado
> "solo ZIP" descrito abajo es histórico; ver ADR-0015 para el vigente.

## Contexto

Los mods llegan como ZIPs de terceros. Un ZIP es un vector clásico: Zip Slip,
bombas de compresión, rutas absolutas, nombres reservados de Windows, archivos
anidados. Además, una instalación a medias no puede dejar el juego roto ni la
desinstalación borrar archivos ajenos.

## Decisión

**Extracción (`SafeExtractor.ExtractZipAsync`)** — validación en dos pasadas:

1. Cabeceras primero: número de entradas, tamaño total declarado, ratio de
   expansión, profundidad — todo antes de escribir un byte.
2. Escritura con contención: `ResolveEntryPath` normaliza cada entrada y exige
   quedar dentro del staging (`..`, absolutas, `C:\`, reservados DOS, trailing
   dot/space se rechazan); los límites se re-evalúan durante la escritura.

Límites iniciales (`ExtractLimits`): 4 GB descargado / 16 GB extraído /
100 000 entradas / 100:1 / profundidad 32 / anidado 3 — configurables dentro de
márgenes seguros. Fallo ⇒ `ExtractionException` con `AppFailure` y borrado del
staging parcial.

**Instalación (`GenericModInstaller`)** — plan → apply → rollback:

- `CreatePlanAsync` clasifica cada archivo (nuevo / conflicto / ejecutable) sin
  escribir nada. El contenido ejecutable exige confirmación explícita
  (MOD-SEC-002) y queda registrado en `UserAcknowledgedExecutables`.
- `InstallAsync` respalda a `.luatools-mods/<provider>-<modId>/` todo archivo
  reemplazado ANTES de sobrescribirlo, copia con hashes SHA-256 post-escritura
  y persiste el `InstalledModRecord` atómicamente.
- `Uninstall` elimina **solo** archivos registrados y restaura los `.bak` —
  jamás borra un directorio entero ni archivos desconocidos.

## Consecuencias

- Positivo: un ZIP malicioso no puede escribir fuera del staging; una
  instalación interrumpida deja un registro `failed` limpiable; el usuario ve
  conflictos antes de decidir.
- Coste: doble lectura del ZIP (cabeceras + extracción) — aceptable.
- Límite conocido: solo ZIP hoy; 7z/RAR requieren dependencia verificada
  (queda como extensión documentada en el backlog de extracción).
