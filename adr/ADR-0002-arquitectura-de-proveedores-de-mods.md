# ADR-0002. Arquitectura de proveedores de mods

**Estado:** deprecada — el feature Mods se eliminó completo (decisión de
producto; ver CONTEXT.md §5). La decisión sigue siendo válida como patrón si
el catálogo de contenido vuelve, pero ningún código la implementa hoy.
**Fecha:** implementado en `Services/Mods/` (ya no existe)

## Contexto

Descubrir, descargar, verificar, extraer e instalar mods de GameBanana, Steam
Workshop y Nexus Mods con una implementación por proveedor habría duplicado
cola, errores, reintentos y pruebas — y acoplado los ViewModels a clientes
concretos.

## Decisión

Cuatro contratos separados, unidos solo por modelos compartidos
(`ModContracts.cs`):

| Pieza | Responsabilidad | No puede |
|---|---|---|
| `IModProvider` | `CanHandle(uri)`, `ResolveAsync`, `DownloadAsync` | instalar |
| `IModProviderRegistry` | URL → proveedor, DI | decidir UX |
| `SafeExtractor` | staging seguro con límites | saber qué es un "mod" |
| `IGameModInstaller` | plan (preview) → apply (write) → rollback | descargar |

Reglas que la separación hace estructurales, no convencionales:

- **Descarga ≠ instalación.** Un provider devuelve un archivo staged; el
  usuario confirma el plan antes de que ningún byte llegue al juego.
- **Un proveedor nuevo = una clase nueva.** Registrarla en DI basta; ni la UI
  ni los demás proveedores se modifican.
- **Errores uniformes.** Todo fallo es `AppFailure` con código estable
  (`mod.gb.not-found`, `mod.ws.unavailable`, `extract.too-large`…), así la UI
  distingue URL inválida / auth / rate-limit / contenido retirado sin parsear
  excepciones.
- **Workshop Path B solo lo público.** `WorkshopPublicProvider` usa
  `GetPublishedFileDetails` y exige `file_url` HTTPS; sin URL pública devuelve
  `mod.ws.unavailable` — nunca simula suscripción ni propiedad.

## Consecuencias

- Positivo: pruebas contractuales únicas (`ModContractTests`) que todo
  proveedor hereda; dedupe por `(provider, modId, version)`.
- Pendiente: perfiles por juego (`MOD-INSTALL-003`) sustituirán el selector de
  carpeta del instalador genérico; Nexus requiere almacenamiento de API key
  (`MOD-NX-001`) antes de implementarse.
