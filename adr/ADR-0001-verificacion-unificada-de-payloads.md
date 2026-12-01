# ADR-0001. Verificación unificada de payloads

**Estado:** aceptada · **Fecha:** implementado en `Services/PayloadVerifier.cs`

## Contexto

LuaTools descarga binarios, manifiestos, archivos Lua y mods desde orígenes
heterogéneos (backend propio, mirrors de GitHub, GameBanana, Steam Workshop).
Cada pipeline verificaba (o no) a su manera; la issue upstream #36 demostró que
una instalación podía colocar binarios sin verificar.

## Decisión

Todo archivo descargado pasa por `PayloadVerifier.Verify` antes de considerarse
válido:

- **Fail-closed:** un payload sin hash esperado se rechaza
  (`verify.no-hash`), salvo rutas históricas explícitas que documenten la
  excepción.
- **Fail-no-retry:** un hash que no coincide es error permanente
  (`verify.hash-mismatch`, `IsTransient = false`). Reintentar una descarga
  corrupta-verificada no la repara; peor, puede re-servir el mismo contenido
  manipulado.
- **Límite de tamaño** obligatorio (`verify.too-large`) para cortar respuestas
  infladas antes de tocar la extracción.
- Los fallos se expresan como `AppFailure` con categoría `Integrity`, de modo
  que la UI distingue "red caída" (reintentable) de "contenido manipulado"
  (jamás reintentable).

## Consecuencias

- Positivo: un solo punto donde endurecer la política; los proveedores de mods
  no pueden saltarse la verificación porque el flujo descarga→extracción→plan
  la exige.
- Negativo: orígenes que no publican hash quedan bloqueados hasta que el
  proveedor lo obtenga de metadatos firmados.
- La firma del índice (SEC-002) sigue pendiente y es la raíz de confianza que
  hará auténticos los hashes transportados.
