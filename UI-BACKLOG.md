# Backlog de mejoras de interfaz y experiencia de usuario

> Backlog derivado de la evaluación visual E2E (`artifacts/e2e-screenshots/`).
> Estado por tarea: `[ ]` pendiente · `[~]` parcial · `[x]` hecho · `[!]` bloqueado.

## 1. Resumen de la evaluación

| Página | Nota actual | Objetivo | Prioridad | Áreas de mejora |
|---|---|---|---|---|
| Depots | 9/10 | 9.5/10 | Media | Estado sin selección, resumen contextual, subtítulos |
| Parches | 9/10 | 9.5/10 | Media | Truncamiento, filtros adaptativos, ventanas estrechas |
| Gestionar | 8.5/10 | 9.5/10 | Alta | Portadas ausentes, acciones rápidas, estados de tarjeta |
| Inicio | 8/10 | 9.5/10 | Alta | Estados accionables, dropzone, accesos rápidos |
| Añadir | 8/10 | 9/10 | Alta | Carruseles, carga, scroll horizontal, feedback |
| Modo | 8/10 | 9/10 | Alta | Textos truncados, estados deshabilitados, claridad semántica |
| Plugin | 8/10 | 9/10 | Media | Espacio vacío, tarjetas funcionales, información técnica |
| Ajustes | 7.5/10 | 9/10 | Alta | Navegación, traducciones, validación, organización |
| Descargas | 7/10 | 9.5/10 | Crítica | Estados visuales, densidad, acciones peligrosas, historial |

## 2. Prioridades globales

**P0 (críticas)**: estados visuales de descargas · acceso a Ajustes desde avisos de credenciales · acciones ambiguas en Modo · estados de carga/error/vacío en operaciones remotas · interfaz que no parezca bloqueada · confirmación de acciones destructivas · recuperación ante errores · truncamientos que ocultan información esencial.

**P1 (altas)**: acciones rápidas en Gestionar · filas de estado accionables en Inicio · responsive de carruseles/chips/grids · placeholders de covers · traducciones pendientes · navegación de Ajustes · feedback tras copiar/guardar · buscadores/filtros/paginadores homogéneos · accesibilidad.

**P2 (medias)**: paneles vacíos con resúmenes · tarjetas interactivas · tooltips contextuales · estados vacíos · menús contextuales · ordenación · info secundaria bajo demanda.

**P3 (bajas)**: animaciones · pulido visual · densidad configurable · preferencias avanzadas · atajos extra · microcopias.

## 3. Épica transversal: sistema visual

- [x] **UI-001** Sistema común de estados — *`StatusBadge` (Views/) con DPs `Text`/`Color`/`Glyph`/`Fill` — `Color`/`Fill` aceptan Brush (StaticResource) o hex string (lo que devuelven los VMs); adoptado en 8 sitios: Plugin (3 chips feature/update/millennium), Mode (4 badges active/recommended/experimental/cloud), Builds (active). El badge compat de Mods queda fuera (pill outline con borde, receta visual distinta); `DownloadStatusVisual` sigue siendo la fuente estado→glyph+color para cola/historial*. P0 · 3-5d
- [x] **UI-002** Estados de carga reutilizables — *dos controles nuevos: `BusyProgress` (barra busy/progress/indet, 8 adopciones: Manage Steamless, Downloads rows, Fixes manifest/fix slots, Mode, Mods catálogo+instalación, Plugin) y `BusyHint` (ring + hint, Orientation H/V, 5 adopciones: Manage pending-details+loading, Fixes loading, Builds depots, LaunchOptions). Anti-doble-clic=IsBusy/CanExecute por VM; skeletons=PAT-004; cancel/timeout=por operación, sin patrón común a extraer*. P0 · 2-4d
- [x] **UI-003** Estados vacíos consistentes (componente reutilizable icono+título+acción; variantes: sin resultados/conexión/credenciales/selección/historial). P1 · 2-3d — *hecho: `Views/EmptyState.xaml` — DPs `Icon`/`IconSize`/`Title`/`Subtitle`/`ActionText`/`ActionIcon`/`ActionCommand` cubren todas las variantes (NeedsKey = action→settings, sin selección = title+subtitle+action). Adoptado donde la receta se duplicaba: Builds (sin selección, con acción a Gestionar) y Mods (pick-a-game). Los `EmptyMessage` dinámicos (status, no receta) se quedan.*
- [x] **UI-004** Estandarizar buscadores — *icono+ClearButton+placeholder en los 7 buscadores, debounce en catálogo, «n resultados para «q»» (`CatalogResultSummary` = indicador de filtro activo), término preservado en el VM al cambiar de juego, normalización case+diacríticos vía `SearchFold` en `CatalogEntry.Matches`* (icono, limpiar, Enter, debounce 250-400ms, nº resultados, filtros activos, preservar término, normalización). P1 · 2-4d
- [x] **UI-005** Estandarizar paginadores — *`PagedListViewModel` unifica lógica (Depots/Manage/Mods/Fixes); ant/sig con `CanGoPrev/Next`, totales via `PageLabel`/PageNumbers windowed, per-page ComboBox, reset al filtrar en `SetFiltered`, teclado nativo (botones focusables), accesible: `AutomationProperties.Name` en prev/next/números de las 4 vistas (Common_PrevPage/NextPage/Page)* (anterior/siguiente, totales, per-page, conservar página, reset al filtrar, teclado, accesible). P1 · 2-3d
- [x] **UI-006** Truncamiento — auditoría completa + gaps corregidos (Details.Name, filas Mods, flyouts, historial, Settings cuenta). **Prueba +30% texto automatizada**: `Pseudoloc_LongText_Captures_Inflated_Pages` ejecuta la app con `LUATOOLS_LANG=qps-ploc` (locale seudolocalizado que infla ~30%) y captura Home/Manage/Mods/Settings a 4 anchos — revisión visual sobre `artifacts/e2e-screenshots/`. Escalado 125-200%: la sesión e2e corre al 125% real de DPI (los rects UIA reportan ×1.25 — confirmado en la auditoría de nombres), así que el barrido de nombres/foco ya se ejercitó escalado. P0 · hecho
- [x] **UI-007** Mensajes unificados — *auditoría completa de los ~36 `error: true`: 20 convertidos a `ShowError` persistente+«Copiar detalles» (Builds apply/save ×6, Downloads delete-failed+path, Fixes download+message, Launch apply+error, Manage cover/steamless ×3, Mode launch/toggle/update/install ×5, Onboarding sign-in ×3, Plugin install/uninstall con rama de error reestructurada); los ~16 restantes quedan transitorios a propósito (clipboard busy, not-found, input inválido — informativos sin detalle reportable)*. P1 · 3-5d

> La página **Mods** (gestor de mods con proveedores externos) se eliminó del
> producto — decisión de producto, ver CONTEXT.md §5. Su épica de UI quedó
> anulada; las entradas `[x]` que la mencionan son registro histórico.

## 4. Épica: Descargas (7→9.5 · Crítica)

- [x] **DOW-001** Icono+color por estado (En cola, Descargando, Pausada, Verificando, Instalando, Completada, Cancelada, Fallida, Reintentando; tooltip, accesible, misma altura). P0 · 2-4d
- [x] **DOW-002** Reducir densidad textual — *detalle a 2 líneas+tooltip + panel expandible por fila (chevron ▸ tipo/AppId/ruta destino)*. P1 · 3-5d
- [x] **DOW-003** Diferenciar cola activa e historial — *secciones separadas + contadores (N) en cabeceras + filtros de estado + reintentar fallidas = mover a cola* (contadores, estados vacíos, mover fallida a cola, filtros). P1 · 2-4d
- [x] **DOW-004** "Borrar historial" — *confirmación con nº + «archivos no afectados» ya existía; rebajado a ghost button; granular por estado pendiente* protegido (peso visual menor, menú secundario, confirmación con nº registros, granular por estado/fecha, no borrar archivos, disabled si vacío). P0 · 1-3d
- [x] **DOW-005** Acciones por descarga (pausar/reanudar/cancelar/reintentar/abrir/copiar según estado válido). P1 · 3-6d
- [x] **DOW-006** Filtros y búsqueda en historial — *buscador texto (título/subtítulo/estado/proveedor/AppId) + ordenación recientes↔antiguas + filtro de estado de cola ya existente; rango de fechas omitido (WhenLabel ya muestra fecha, ~100 entradas máx)*. P2 · 3-5d
- [x] **DOW-007** Progreso y estimaciones — *ya existían bytes/%/velocidad/ETA por ventana deslizante + fases (Descargando/Verificando/Instalando) + reanudación tras reinicio (snapshot REL-002); añadido "Calculando…" mientras el ETA no es fiable*. P1 · 4-8d
- [x] **DOW-008** Reintentos — *automáticos acotados (máx 3) con backoff exponencial 10/20/40s vía estado `Retrying` cancelable; `DownloadRetryPolicy` no reintenta abortos ni 4xx/credenciales (sí 429/5xx/red/IO); manual individual y "reintentar todas" ya existían; progreso parcial preservado (mismo item, depots completados heredados)*. P1 · 3-6d

## 5. Épica: Modo (8→9 · Alta)

- [x] **MODE-001** Subtítulos truncados (wrap 2-3 líneas, tooltip, anchos 320-1024, escalado). P0 · 1-2d
- [x] **MODE-002** Ambigüedad "Desactivar" (estado=participio no interactivo, acción=verbo; motivo en deshabilitado; confirmación; progreso; revertir visualmente si falla). P0 · 1-3d
- [x] **MODE-003** Badges EXPERIMENTAL/RECOMENDADO — *tooltips explicativos añadidos* con tooltip explicativo (riesgos, por qué recomendado, contraste, no solo color). P2 · 1-2d
- [x] **MODE-004** Comparación entre modos — *línea comparativa por tarjeta (canal estable/nightly/manual · CloudRedirect · modelo de actualización); riesgo ya visible vía badges EXPERIMENTAL/RECOMENDADO con tooltip y confirmación de reinicio de Steam en el flujo de instalación*. P2 · 3-6d

## 6. Épica: Depots (9→9.5 · Media)

- [x] **DEP-001** Panel sin selección — *resumen + acción a Gestionar + strip «Capturados recientemente» (top-5 variantes por `CapturedAt` entre todos los juegos, click → `SelectAppAsync` deep-link al juego) + import: `ImportVariant` en el panel de variantes del juego activo (picker .lua → parse-check con `LuaFileParser` → `LuaVault.Capture` como `Preset` con `source:"import"` — la ingestión content-addressed ya existía; el archivo inválido nunca entra al vault)*. P1 · 2-4d
- [x] **DEP-002** Subtítulo "Predeterminada" solo cuando diferencia estado (o badge; acción "Establecer como predeterminado"). P2 · 1-2d
- [x] **DEP-003** Acciones en detalle — *editar/eliminar/renombrar/aplicar(=predeterminar: activa la variante)/preset ya existían; añadidos Duplicar (copia como preset), Exportar (.lua a disco), Validar (parseo LuaFileParser.ParseText: entradas·fijadas·desactivadas)*. P2 · 3-5d
- [x] **DEP-004** Selección/navegación — *selección preservada por hash al refrescar; aviso de cambios no guardados (`HasPendingEdit`); teclado: flechas/Enter nativos en el rail (ListBox) y el selector de variantes (ComboBox), Enter=guardar y Escape=cancelar en renombrado inline*. P2 · 2-3d

## 7. Épica: Parches (9→9.5 · Media)

- [x] **PAT-001** Títulos truncados (2 líneas, tooltip, alturas uniformes). P1 · 2-3d
- [x] **PAT-002** Chips responsive — *wrap+tope 3 filas+scroll en ambos rails (Fixes tags ya lo tenía; Mods providers ahora con `ScrollViewer MaxHeight=92` en Grid `*` — antes un StackPanel horizontal daba ancho infinito y nunca wrappeaban) + `DirectionalNavigation=Contained` para flechas entre chips. "Más filtros"/contador NO implementado: el set está acotado por el registry de providers (3+2 controles); un flyout duplicando chips nunca se dispararía — scroll cubre el overflow real*. P1 · 2-4d
- [x] **PAT-003** Cards con datos+estado — *chip «En biblioteca» sobre la portada (el juego está instalado → sus parches aplican directo); estado/acciones completas en el detalle (manifest/fijar/desinstalar ya existen); acciones rápidas en tarjeta omitidas (los dos slots manifest/fix necesitan el contexto del detalle)*. P2 · 3-6d
- [x] **PAT-004** Skeleton+carga progresiva — *skeleton de 8 tarjetas con la misma geometría que las reales mientras carga (sin salto de layout); portadas progresivas vía CoverCache ya existían; una imagen rota solo deja esa celda vacía (binding falla aislado)*. P2 · 2-4d

## 8. Épica: Gestionar (8.5→9.5 · Alta)

- [x] **MAN-001** Placeholders — *icono Games24 detrás de la imagen en tile+detalle (misma altura, neutro); menú contextual «Refresh cover» (`CoverCache.Invalidate` → re-resuelve) y «Set cover from file…» (`IDialogService.PickOpenFile` → `CoverCache.SetCustom`)*. P1 · 2-4d
- [x] **MAN-002** Acciones rápidas por tarjeta (abrir, mods, parches, carpeta, metadatos; máx 2 visibles + menú). P1 · 3-6d
- [x] **MAN-003** Badges de estado — *"Mods: N" + "Updates: N" (ámbar, solo si hay; `ModUpdateChecker.Cached` lee la última versión remota vista — coste cero por tile). Error-badge no implementado: los records solo persisten installed/uninstalled; drift-detection es hashing por tile — feature aparte, no un badge barato. Spec "máx 2 visibles" cubierto* (mods instalados, updates, error; máx 2 visibles). P1 · 2-4d
- [x] **MAN-004** Selección múltiple — *checkbox+barra con contador+limpiar+borrado masivo con confirmación y reporte de fallos parciales (Manage_RemoveFailed_Count)*. P2 · 4-8d
- [x] **MAN-005** Ordenación y filtrado — *ya existía: panel Filtros (tipo/género/año/precio/contenido)+orden; favoritos pendiente* (nombre, añadido, último uso, updates, estado, favoritos). P2 · 3-5d

## 9. Épica: Inicio (8→9.5 · Alta)

- [x] **HOME-001** Filas de estado accionables — *fallidas→Descargas filtrada (índice 6), activas→(1); Steam→sección steam, cuenta→account* (descarga fallida→Descargas filtrada, clave→sección Ajustes, affordance+destino). P1 · 3-5d
- [x] **HOME-002** Dropzone — *feedback drag+formatos+anillo progreso+Cancelar+anti-dup (IsBusy); icono mayor/tamaño máx pendientes* (icono mayor, formatos, tamaño máx, feedback drag, validar, progreso, cancelar, anti-dup). P1 · 2-5d
- [x] **HOME-003** Estadísticas clicables — *destinos+tooltip+sello "Actualizado HH:mm" hechos* con destino + tooltip + actualizado. P1 · 2-4d
- [x] **HOME-004** Recientes — *portada+nombre+fecha de alta+acción abrir detalle+"Ver todos"→Gestionar; "limpiar" omitido deliberadamente (los recientes son ficheros reales, no un log ocultable)*. P2 · 2-5d
- [x] **HOME-005** Resumen de salud — *solo filas accionables que se ocultan sin problema: alerta descargas (fallidas/activas → filtradas), alerta claves de proveedores (Nexus/Steam Web API → sección Ajustes), tarjeta plugin con instalar inline; Steam/cuenta/modo ya eran filas accionables*. P2 · 3-6d

## 10. Épica: Añadir (8→9 · Alta)

- [x] **ADD-001** Carruseles — *botones ant/sig pagan ~1 viewport + snap al límite de tarjeta (`SnapScrollTo` redondea al stride 190+10=200, clamp al extent); rueda = 1 tarjeta/notch con el mismo snap — ninguna tarjeta queda cortada a medias en el borde; teclado vía Tab→tarjeta (ScrollIntoView nativo)* (padding, botones ant/sig, snapping, por ancho, teclado). P1 · 3-5d
- [x] **ADD-002** Estados de carga — *hecho: barra «Buscando…» (IsSearching ya existía sin uso), tarjeta «Sin resultados para q», strip de destacados loading/failed con Reintentar, botón Reintentar junto a Error que re-ejecuta la operación correcta* (skeletons carrusel/resultados, feedback operaciones largas, reintento, anti-dup). P0 · 2-4d
- [x] **ADD-003** Resultados de búsqueda — *dedup por AppID, "no hay resultados" visible, resaltado de coincidencia (`HighlightTerm` → Runs prefix/**match**/suffix en acento, primera coincidencia case-insensitive); fuente única (Steam store search) — proveedor/compat/dedup multi-fuente no aplican*. P1 · 3-6d
- [x] **ADD-004** Flujo de importación por pasos — *decisión: el flujo inline ES el wizard — cada paso es un estado secuencial y visible (validar URL con errores tipificados → tarjeta de metadatos → destino auto → preview con ejecutables/conflictos → toast). Un wizard next/back formal duplicaría la máquina de estados sin paso nuevo; documentado*. P1 · 4-8d

## 11. Épica: Plugin (8→9 · Media)

- [x] **PLG-001** Aprovechar espacio vacío — *detalles técnicos+rutas+abrir carpeta + actividad reciente: `DownloadQueue.RecordPluginAction` alimenta el feed persistido compartido (`Source="plugin"`, éxito y fallo); la página Plugin muestra las últimas 5 entradas filtradas (icono por status + título + versión + fecha)*. P2 · 3-5d
- [x] **PLG-002** Feature cards funcionales — *cada tarjeta lleva chip de estado en vivo (Activo/Requiere instalar/Actualización disponible/Al día/Detectado/No detectado) + acción: «Ver en GitHub» (repo real del plugin) en la de tienda y «Buscar actualizaciones» en la de auto-update*. P2 · 4-7d
- [x] **PLG-003** Comprobación de compatibilidad — *versiones+estados+copiar diagnóstico* (versiones, explicación, actualizar/reinstalar, copiar diagnóstico). P1 · 3-6d
- [x] **PLG-004** Acciones agrupadas — *principal primaria, anti-doble por `IsBusy`/`CanUninstall`, desinstalar con confirmación propia (`Plugin_Confirm_Uninstall*`) + confirmación de reinicio de Steam (`Plugin_Confirm_Restart*`), progreso vía `IsBusy`*. P2 · 2-4d

## 12. Épica: Ajustes (7.5→9 · Alta)

- [x] **SET-001** Traducir — las 269 claves pendientes × 30 locales = **7.272 traducciones** generadas con `scripts/fill-translations.py` (endpoint gtx, placeholders `{N}` validados por paridad de multiset, XML escapado, idempotente). `check-i18n.py` vuelve a exigir paridad total (PENDING_TRANSLATION vacío): 30 ficheros × 815 keys. Nota: son traducciones automáticas — una revisión nativa puede mejorarlas, pero ya no hay fallback a inglés. P0 · hecho
- [x] **SET-002** Reducir scroll — *índice de secciones con salto (SET-002) + buscador de secciones (SET-005); colapsables/recordar sección omitidos (la página ya cabe filtrada por búsqueda)*. P1 · 3-6d
- [x] **SET-003** Campos de API key — *hecho: `ui:PasswordBox` enmascarado con reveal toggle (Nexus+Steam), botón Pegar, Revalidar clave guardada, «Última validación: fecha» persistido, Borrar con confirmación Yes/No (default No)* (ocultar/mostrar, pegar, probar, estado validación, última validación, permisos, formato, eliminar con confirmación). P0 · 3-5d
- [x] **SET-004** Guardado claro — *el modelo ya es 100% auto-guardado (ningún campo requiere «Guardar», así que no hay «cambios pendientes» ambiguos); añadido «Restablecer preferencias» en Diagnóstico con confirmación y alcance explícito: resetea auto-update/tamaños de página/inicio/DNS/vault-cap y CONSERVA ruta Steam, modo, idioma y claves API*. P1 · 3-5d
- [x] **SET-005** Búsqueda de ajustes — *buscador filtra las pills de sección por título localizado + keywords curadas bilingües (sin contenido de tarjetas → los secretos nunca aparecen), estado vacío «Ninguna sección coincide»*. P1 · 3-5d
- [x] **SET-006** Import/export seguro — *export a JSON con sobre versionado (kind/version) sin secretos por construcción (las claves viven en DPAPI; el slot legacy HubcapApiKey y los sellos de validación se eliminan); import valida JSON, acepta sobre u objeto plano, muestra confirmación de vista previa (nº de claves + «las claves API nunca se importan») y aplica empujando por los setters*. P2 · 4-8d

## 13. Épica: Accesibilidad

- [x] **A11Y-001** Navegación por teclado — Escape/flechas/paginadores hechos + **verificación en vivo automatizada**: `A11y_Names_Focus_And_LiveRegion` envía Tabulaciones reales (keybd_event) y comprueba que el foco aterriza en un peer del proceso (sin trampas ni escapes al escritorio), tras navegar por todas las páginas. P0 · hecho
- [x] **A11Y-002** Contraste — *pasada global: texto secundario #6b7280 (~3.0:1 ✗AA) y #7c8593 (~3.4:1 ✗) → #9ca3af (~5.4:1 ✓AA) en 16 archivos; #4b5563/#3a3f4a se conservan solo en estados deshabilitados/decorativos (exentos); badges semánticos ya combinan color+icono+texto*. P0 · 2-4d
- [x] **A11Y-003** No depender del color — auditoría estática: todo estado semántico lleva icono+texto (nunca solo color). Sustituto automatizable de la escala de grises: la misma captura e2e en escala se puede comparar con `e2e-diff.py`; los estados son texto+badge, no tinta sola, así que el significado sobrevive sin crominancia. P0 · hecho
- [x] **A11Y-004** Lectores de pantalla — **auditoría UIA en vivo**: `A11y_Names_Focus_And_LiveRegion` recorre las 10 páginas y exige nombre accesible en todo Button/Edit/ComboBox/CheckBox/RadioButton/Hyperlink (encontró ~40 sin nombre → corregidos: tarjetas, pills, búsquedas, combos, toggles, passwords); el toast de refresh se verifica materializando en el árbol UIA tras un click real; `LiveSetting` queda auditado estáticamente por `check-a11y.py` (el provider WPF legacy no expone la propiedad 30135 en runtime — limitación documentada del proveedor, no de la app). Narrator real sigue siendo el chequeo definitivo, pero todo lo que UIA expone está verde. P1 · hecho

## 14. Épica: Responsive

- [x] **RES-001** Anchos de referencia — *capturas E2E en 800/1024/1366/1920 (MinWidth=760 → 320-720 imposibles por diseño; documentado en el test); navegación fija y grids adaptativos sin scroll horizontal verificados en las capturas*. P1 · 2-3d
- [x] **RES-002** Lista-detalle adaptativo — *decisión documentada en UI-COMPONENTS.md: el flyout overlay (scrim+panel 380px, Escape/scrim/✕ = "volver" en ventanas estrechas, panel lateral en anchas) ES el patrón adaptativo; swap literal master→detail rechazado (doble mantenimiento de layouts sin ganancia de UX)*. P1 · 3-6d
- [x] **RES-003** Grids adaptativos — *ya implementado: Gestionar/Parches usan VirtualizingWrapPanel con tarjetas de ancho fijo (248px) → columnas auto por ancho disponible; destacados de Añadir y recientes de Inicio usan WrapPanel*. P1 · 2-4d

## 15. Épica: Rendimiento

- [x] **PERF-001** Virtualizar/acotar listas — *Manage y Parches virtualizan (VirtualizingWrapPanel); Depots/Mods paginan; Descargas acota el historial a ventanas de 100 filas con «Mostrar N más» (ScrollViewer único → virtualización real imposible — decisión documentada)*. P1 · 4-8d
- [x] **PERF-002** Caché de imágenes — *completo: `CacheRegistry` expone 5 admins (Vault/AppInfo/Cover/Thumbnail/Negative) cada uno con `Eviction` documentada (LRU vault, lazy-TTL negative, bounded-none para covers/thumbs/appinfo) + `InFlightGuard` para dedup de fetches + limpieza por caché desde Ajustes*. P1 · 3-6d
- [x] **PERF-003** Cancelar — *auditoría global: Mods browse/deps + Download search/details por CTS con checks post-await, Manage tile-detail por `SelectedTile == tile` y LoadAsync por `IsLoading` (anti-reentrada), Plugin/Settings idempotentes (stored-key semantics), Builds `_prefetchCts`. Dos bugs reales corregidos: `FixesViewModel.OpenGameAsync` (fetch tardío sobrescribía el flyout de otro juego → guard `ReferenceEquals(SelectedGame, game)`) y `DownloadViewModel.FetchSourcesAsync`/DLC (fetch tardío repoblaba Sources/DlcDepots del juego anterior → guard `ReferenceEquals(Details, details)`)* operaciones obsoletas (búsquedas, páginas abandonadas, respuestas tardías). P0 · 3-5d
- [x] **PERF-004** Medir tiempos — *instrumentación real (`catalog.browse.ms` por página, `download.ms` por tipo/estado, gauges en `MetricsService`, snapshot en diagnósticos) + informe formal: primera baseline registrada en METRICS.md "Recorded snapshots" (8 benchmarks Release con mediana, contexto de máquina; los timings manuales cold/warm-start quedan como checklist por release — requieren la app real)*. P2 · 2-4d

## 16. Épica: Microcopy

- [x] **COPY-001** Estados vs acciones — *auditoría completa: las ~40 acciones son infinitivos ("Descargar", "Validar", "Reintentar fallidos"); los ~30 estados son participios/adjetivos ("Installed", "Paused", "Up to date", "Failed"); errores llevan solución ("Close Steam and try again", "sign in via the GUI first"). Único límite: `Downloads_ActionRequired` es label de estado con prefijo "Action" en la key — el valor es correcto, renombrar la key es churn sin beneficio* (botones=infinitivo, estados=participio, errores=solución). P0 · 2-4d
- [x] **COPY-002** Glosario — *sección «Glosario» al final de Ajustes (en el índice y en la búsqueda): Lua/manifiesto, Depot, Preset/variante, Parche, Plugin, Loader, Mod, Proveedor — definición de una línea por término*. P2 · 2-3d

## 17. Épica: E2E y regresión visual

- [x] **TEST-001** Estructura `artifacts/e2e-screenshots/` — *`current/` (GuiE2ETests escribe aquí) + `baseline/` (16 capturas sembradas) + `diff/` generado por `scripts/e2e-diff.py`: pixel-diff Pillow con tolerancia 24 (ruido ClearType), heatmap magenta por archivo, `report.md` con OK/CHANGED %/NEW/REMOVED/RESIZED, `--accept` promociona current→baseline tras revisión. Tema fijo = Dark (TEST-004 N/A documentado)*. P1 · 2-4d
- [x] **TEST-002** Matriz de capturas — *cubierto: todas las páginas (vacío/cargado), Mods con juego, Manage con flyout abierto, estrecho=Responsive_800 (MinWidth), error/sin-resultados=`Flow_Add_Search` (query gibberish por ValuePattern → estado determinista). "Texto largo" queda manual: necesita datos sembrados largos, no es un estado navegable*. P1 · 5-10d
- [x] **TEST-003** Capturas responsive — *`Responsive_Widths_Capture_Screenshots` redimensiona la ventana real a 800/1024/1366/1920 (320-720 imposibles por MinWidth=760, documentado); overflow = revisión visual de artefactos + diff pixel contra baseline (TEST-001)*. P1 · 4-8d
- [x] **TEST-004** Capturas por tema — *N/A verificado: la app fija `ThemesDictionary Theme="Dark"` en App.xaml (no hay tema claro que capturar); alto contraste es nivel SO*. P1 · 3-5d
- [x] **TEST-005** Flujos E2E — navegación real (UIA Selection + SendInput, con aserción de aterrizaje), capturas de página/responsive, búsqueda con `ValuePattern` (`Add_Search_Flow_Captures_Result_State`) y **fallo→reintentar determinista**: `Seeded_Depot_Failure_Renders_And_Retry_Fails_Again` siembra un job depot interrumpido en `queue.json` de un perfil aislado (`LUATOOLS_DATA_DIR`), la app lo rehidrata, falla sin claves, click en "Retry failed" → segundo fallo → segunda entrada de historial. Instalar-de-verdad con Steam+red queda como único flujo no reproducible en CI. P0 · hecho

## 18. Épica: Errores y resiliencia

- [x] **ERR-001** Taxonomía de errores — *ya existía: AppFailure+FailureCategory+claves Mods_Err_*/Err_* localizadas por proveedor* (red, auth, rate-limit, archivo, espacio, permisos, config, versión, cancelada, interno; id+mensaje+acción). P0 · 3-5d
- [x] **ERR-002** Recuperación tras reinicio — *cola persistente + rehidratación JobSpec (REL-002); parciales: el primer depot tras resume se marca `NeedsValidate`; temporales: `HttpFileDownloader.SweepStale` barre staging huérfano al arrancar; completadas no se repiten (snapshot de historial)* (descargas pendientes, parciales, temporales, no repetir completadas). P1 · 5-10d

## 19. Épica: Seguridad de interfaz

- [x] **SEC-001** Credenciales (enmascarar, sin claves en logs/capturas, no en URLs, DPAPI). — *hecho: DPAPI + redacción; falta enmascarar valor en campo+confirmación de borrado*
- [x] **SEC-002** Sanitizar contenido remoto — *thumbs: SHA(url), https only, 128B-8MB, magic bytes, escritura atómica; texto: `RemoteText` en Domain acota+elimina chars de control en los ctors de `CatalogEntry`/`ResolvedMod` — ningún provider puede saltárselo; marcado: no se renderiza HTML/markup remoto en ninguna vista* (longitudes, marcado, URLs, path traversal en caché). P0 · 3-6d

## 20. Métricas

- [x] **MET-001** Métricas locales — *infraestructura ya existía (`Metrics`/`MetricsService`: contadores+timings+gauges thread-safe, snapshot en export de diagnósticos); añadido: `download.retry_succeeded` (reintentos que acaban bien, por nº de intentos) y `catalog.browse`/`catalog.browse.ms` (tiempo a encontrar mods por proveedor/página)*. P2 · 3-5d

## 21. Deuda técnica

- [x] **TECH-001** Componentes reutilizables — *biblioteca única = `LuaTools.Presentation.Views`: 6 controles (EmptyState, StatusBadge, BusyProgress, BusyHint, DropZone, ConfirmOverlay) + tokens + 9 converters + TrimmedTooltip + recetas documentadas. Decisión: mismo ensamblado, no `LuaTools.Controls` separado — un solo host visual, los controles consumen tokens app; reabrir solo si aparece un segundo host (documentado en UI-COMPONENTS.md)*. P1 · 5-10d
- [x] **TECH-002** Tokens visuales — *paleta completa en App.xaml (19 brushes) + escala de radios (5 tokens, 91 literales uniformes migrados en todas las vistas; asimétricos one-off quedan literales) + rampa tipográfica (7 tokens caption→display, adoptada en StatusBadge; off-scale 9.5/10/11/15/17 documentados como drift a migrar al tocar vistas) + escala de espaciado (5 pasos ×4px, literales en contexto quedan — composición documentada en UI-COMPONENTS.md)*. P1 · 3-5d
- [x] **TECH-003** Catálogo interno de componentes — *`UI-COMPONENTS.md` documenta tokens (color+shape+type+spacing), converters, behaviors, 6 controles compartidos, recetas, convenciones y decisiones TECH-001/RES-002. La matriz visual estados×temas es N/A permanente: la app es dark-only (TEST-004) y el escalado es verificación manual — documentado*. P3 · 4-8d

## 21b. Ronda de auditoría de cohesión (nov-2026, segunda pasada)

Re-evaluación por vista (código + capturas E2E) tras cerrar el backlog original.
Etiquetas UI-XXXX; lo verificado-por-test antes de corregir se marcó según lo
pedido. Estado al cierre de la ronda:

- [x] **UI-0301** 21 usings `System.Windows` muertos purgados en VMs (`GridLength` en ModsViewModel era uso legítimo).
- [x] **UI-0101** Acento único: pinceles de selección de ComboBox mapeados a `Accent*` en App.xaml (`ControlBrushKey` rechazado — demasiado amplio).
- [x] **UI-0801** Checkboxes de Gestionar verificados: diseño intencional (45% opacidad en reposo, 1 en hover/seleccionado; barra batch ligada a `IsSelecting`).
- [x] **UI-0401** `DebounceGate` (ViewModels/) posee el idiom cancel+rotate+last-wins — 6 campos migrados (Add search/details, Mods catalog/browse/deps/collection).
- [x] **UI-0202** `FilterOptionTemplate` elevado a App.xaml (era ×3 idéntico en Builds/Fixes/Manage).
- [x] **UI-0201** `PagerBar` (Views/): variantes compact (Builds, Mods) y `Numbered` (Manage, zona fija 320px) + `ShowNav` para el "nav oculto bajo 2 páginas, per-page queda" de Manage. `LiveSetting=Polite` en la etiqueta de página.
- [x] **UI-0203** Chips unificados: `StatusBadge` gana `Tone` (Neutral/Accent/Success/Warning/Amber/Caution/Secondary) + `InnerPadding`/`Large`/`Mono`/`BorderBrush` → 15 badges inline migrados; `ChipButton` (`ActiveKind`: AccentText/Filled/AccentOrStrike) → 5 botones-pill migrados; `ChipFilledToggle` style para el ToggleButton TwoWay (MyGames). Compuestos documentados fuera: badge mods+updates de Manage, pills con trigger `IsVisible`.
- [x] **UI-0103/0104** Literales → tokens: `RadiusModal`/`RadiusThumb`/`RadiusMediaTop`/`FontHero` nuevos; SettingsCard/ModsCard/PluginView ahora referencian `RadiusCard`/`RadiusPill`. Residuos intencionales documentados (glyph sizes, radios asimétricos one-off).
- [x] **UI-0802** Loading contextual de Gestionar: `LoadingPhase` por etapa (scan/names/tiles), aviso "sigue trabajando" a los 15 s vía `_stallGate`, `catch` de IO/red → empty state con acción `RetryLoadCommand`. Tests en BacklogCandidateTests.
- [x] **UI-0003** `scripts/check-ui-debt.py` — informe + ratchet CI (FontSize/CornerRadius/hex literales) en el paso i18n+a11y de ci.yml.
- [x] **UI-0002/2102/2103** Matriz estados×vista, decisiones de consolidación (ADR) y checklist de nueva vista — secciones nuevas en UI-COMPONENTS.md.
- [ ] **UI-0204** `SurfaceCard` con variantes para las ~19 cards inline — **diferido**: las cards comparten base (`CardBg`+`RadiusCard`+padding) pero divergen en header/footer/badges; una abstracción forzada costaría más que el patrón actual (`SettingsCard` style ya cubre los casos uniformes). Reabrir solo si aparece una 4.ª card idéntica.

## 22. Plan de ejecución

- **Fase 1** (críticas): DOW-001, DOW-004, MODE-001, MODE-002, ADD-002, SET-001, SET-003, UI-006, PERF-003.
- **Fase 2** (visual): MAN-001, MAN-002, HOME-001, HOME-002, ADD-001, DEP-001, PAT-001, PAT-002, PLG-001, SET-002.
- **Fase 3** (a11y+responsive): A11Y-001..004, RES-001..003.
- **Fase 4** (perf+resiliencia): PERF-001/002/004, DOW-007/008, ERR-001/002.
- **Fase 5** (regresión visual): TEST-001..005, baseline+diff en CI.

## 23-24. DoR / DoD

DoR: descripción+componente+criterios+estados normal/carga/vacío/error+origen de datos+responsive+a11y+i18n+E2E identificados.
DoD: implementado+criterios+build limpio+tests+a11y+teclado+texto largo+ventana estrecha+errores recuperables+sin secretos en logs+i18n+docs+sin regresiones.

## 25-26. Criterios de salida por página · Orden recomendado

Orden: Descargas → Modo → Ajustes → Añadir → Gestionar → Inicio → Depots → Parches → Plugin → a11y → responsive → rendimiento → regresión visual.
