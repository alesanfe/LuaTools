# Registros de decisiones arquitectónicas (ADR)

Formato: contexto → decisión → consecuencias. Estado ∈ {propuesta, aceptada,
deprecada, reemplazada por ADR-XXXX}.

| ADR | Tema | Estado |
|---|---|---|
| [ADR-0001](ADR-0001-verificacion-unificada-de-payloads.md) | Verificación unificada de payloads (SEC-003) | aceptada |
| [ADR-0002](ADR-0002-arquitectura-de-proveedores-de-mods.md) | Proveedores de mods: contratos y separación (MOD-001) | deprecada — feature Mods eliminado |
| [ADR-0003](ADR-0003-extraccion-segura-y-rollback.md) | Extracción segura y rollback de instalaciones (MOD-SEC-001, MOD-INSTALL-001) | aceptada |
| ADR-0004 | WPF + .NET 8 como plataforma de escritorio | propuesta (pendiente) |
| ADR-0005 | Microsoft.Extensions.Hosting y composición DI | propuesta |
| ADR-0006 | LuaVault direccionado por contenido | propuesta |
| ADR-0007 | Cola de descargas con deduplicación | propuesta |
| ADR-0008 | Fuentes de manifests como estrategias configurables (RES-001) | propuesta — depende de RES-001 |
| ADR-0009 | Firma Ed25519 del índice y rotación de claves (SEC-002) | propuesta — depende de SEC-002 |
| ADR-0010 | Política de caché negativa | propuesta |
| ADR-0011 | Contrato GUI ↔ DLL (BetterSteamTools) | propuesta |
| ADR-0012 | Estrategia offline / degradada (RES-004) | propuesta |
| ADR-0013 | Actualización y rollback (Velopack + SUP-001) | propuesta |
| [ADR-0014](ADR-0014-workshop-via-steamcmd-no-ugc-poc.md) | Workshop vía SteamCMD; PoC UGC descartado (MOD-UGC-001) | deprecada — feature Mods eliminado |
| [ADR-0015](ADR-0015-contrato-unico-de-extraccion.md) | Contrato único de extracción zip+7z: ArchiveReader, pipeline único, rollback (sustituye el estado zip-only de ADR-0003) | aceptada |
| [ADR-0016](ADR-0016-esquemas-goldberg-fuente-externa.md) | Esquemas Goldberg: cadena cache→backend→webapi→manual con ausencia tipada y dependencia externa honesta | aceptada |

Las ADR `propuesta` se redactan cuando se ejecuta el issue de backlog asociado;
documentarlas antes congelaría decisiones que el issue aún puede cambiar.
