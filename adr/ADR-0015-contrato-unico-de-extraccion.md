# ADR-0015. Contrato único de extracción de archivos

**Estado:** aceptada · **Fecha:** implementado en `Infrastructure/FileSystem/`
(`ArchiveReader`, `ArchiveEntryIO`, `SafeExtractor`) — **sustituye el estado
"solo ZIP" de ADR-0003**.

## Contexto

ADR-0003 fijó la extracción segura para ZIP. La sesión de deuda técnica pidió
eliminar por completo la duplicidad zip/7z: dos pipelines paralelos divergen
(uno se parcha, el otro no), los límites vivían dispersos en `ExtractLimits`,
y los consumidores tocaban `ZipArchive`/`SharpCompress` directamente — cada
call site reimplementaba (mal) la validación de rutas. Además había que
detectar el formato por contenido, no por extensión: un `.zip` que contiene
7z (o texto) es un ataque de confusión, no un caso borde.

## Decisión

**Una sola puerta, un solo pipeline.**

- `ArchiveReader` (`Infrastructure/FileSystem`) es el **único** componente que
  interpreta contenedores: abre zip y 7z vía SharpCompress tras verificar
  magic bytes (`PK\x03\x04`/`PK\x05\x06`/`PK\x07\x08`, firma `37 7A BC AF 27
  1C`). La extensión debe coincidir con el contenido — discrepancia →
  `extract.format-mismatch`; extensión no soportada →
  `extract.unsupported-format`; firma ausente o estructura rota →
  `extract.corrupt`. Expone `ArchiveEntryDescriptor` (path, tamaños
  declarados, flags de cifrado/enlace, `OpenStream` de un solo uso) — ningún
  consumidor ve tipos `ZipArchive`/`SharpCompress`.
- `SafeExtractor` ejecuta **un pipeline único** para ambos formatos:
  - *Fase A (plan)*: valida TODAS las entradas antes de escribir un byte —
    traversal, absolutas/UNC, `:` (drive **y** ADS), caracteres de control,
    nombres de dispositivo Windows, trailing dot/space, profundidad/longitud,
    colisiones normalizadas (duplicados exactos, variantes de caso en NTFS,
    `a//b` vs `a/b`), límites de entradas/bytes/ratio/nested.
  - *Fase B (escritura)*: contabilidad real de bytes en streaming — un
    archive que miente en su tamaño declarado aborta (`extract.size-mismatch`);
    caps por entrada y total se re-evalúan en vivo; `EnsureNoReparsePoint`
    rechaza escribir a través de junctions/symlinks dentro del destino;
    preflight de espacio libre con 5 % de margen.
  - Fallo en cualquier punto → borrado de lo escrito (extracción in-place) o
    rollback completo (staged).
- `ExtractArchiveStagedAsync` = "extract then promote": staging hermano
  único (`*.staging-*` + marker `.luatools-op` con pid+ticks), commit por
  rename same-volume — los archivos existentes se mueven primero a
  `*.backup-*`, se promueven los nuevos, y cualquier fallo revierte todo
  (rollback restaura backups y elimina promovidos). Lock por destino
  (`ConcurrentDictionary` de `SemaphoreSlim`) serializa commits al mismo
  target sin bloquear destinos distintos. El sweeper de staging huérfanos
  solo borra dirs con marker de proceso muerto o sin marker y >24 h;
  **los `*.backup-*` nunca se borran solos** — pueden contener la única copia
  de lo sobrescrito (recuperación manual documentada).
- `ExtractionPolicy` (Domain) es la única fuente de límites, con presets
  `Default`/`UserSupplied`/`InternalPayload` y `Validate()` que rechaza
  configuraciones absurdas. `ExtractLimits` queda eliminado.
- Errores tipados: `ExtractionException` con códigos `extract.*` estables
  (unsafe-path, absolute-path, drive-or-ads, reserved-name,
  trailing-dot-space, bad-chars, duplicate-entry, path-too-deep/long,
  name-too-long, too-many-entries, entry-too-large, too-large,
  expansion-ratio, size-mismatch, nested-archive, encrypted,
  link-not-allowed, format-mismatch, unsupported-format, corrupt,
  insufficient-space, commit-failed, rollback-failed, io-failure,
  canceled) — nunca un `Exception` genérico con texto libre.
- `ArchiveEntryIO.CopyBounded`/`CopyToFile` dan a los consumidores que
  instalan entries sueltas (lua files, manifests) la misma honestidad
  declared-vs-actual sin pasar por el pipeline completo.
- **Gate arquitectónico**: `ArchitectureTests.Archive_Reads_Go_Through_
  ArchiveReader_Only` escanea `src/**/*.cs` — tokens SharpCompress confinados
  a `ArchiveReader.cs`, APIs de lectura de `System.IO.Compression`
  (`ZipArchiveMode.Read`, `ZipFile.OpenRead`, `ExtractToDirectory`,
  `ZipArchiveEntry`, `ExtractToFile`) baneadas en todo el árbol, y
  `new ZipArchive(` solo legal con `ZipArchiveMode.Create` explícito
  (escritura propia: diagnósticos, backups de savegames).

## Consecuencias

- Positivo: zip y 7z reciben garantías idénticas por construcción (mismo
  pipeline, mismos límites, mismos códigos); los 9 consumidores migrados
  (`LuaInstaller`, `ManifestJobFactory` Denuvo, `SaveGameManager`,
  `UnlockerService`, `ApiManifestSource`, `ManifestFile`, `DropInstallViewModel`,
  `AddViewModel`, `IsInstallable`) ya no pueden divergir; la confusión
  extensión/contenido está cerrada por magic bytes; rollback real en installs.
- Coste: SharpCompress sustituye a `System.IO.Compression` para lectura
  (dependencia nueva, pinneada 0.50.11 — ver cadena de suministro abajo);
  doble pasada sobre entradas (validación + escritura) — aceptable.
- Límite conocido y honesto: `EnsureNoReparsePoint` es mitigación TOCTOU
  best-effort (un junction puede ser insertado entre check y write por un
  atacante con acceso local al FS — fuera del modelo de amenaza del
  archivo hostil remoto); entradas cifradas y symlinks se rechazan por
  política, no se soportan; formatos futuros (rar, tar) exigen ampliar
  `ArchiveFormat` + `DetectFormat`, nunca un segundo pipeline.
- Cadena de suministro: SharpCompress 0.50.11 fijado en
  `Directory.Packages.props` (0.50.12 descartada por <7 días — cooldown);
  SBOM y `dotnet list package --vulnerable` documentados en SECURITY.md.
