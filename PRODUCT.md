# RackPulse

> Estado real a 2026-12-02, leído del código, de `docs/adr/`, `docs/P2-0-foundation.md`, `docs/P3-0-foundation.md`, `docs/perf/M2-11-medicion.md` y de `git log`.
> Convención: **[Hecho]** = comprobado en código o documento. **[Suposición]** = no consta en ningún documento.
> Detalle técnico: `docs/architecture.md`, `docs/setup.md`, `docs/quality.md`. Diseño: `docs/design.md`.

## Problema y objetivo

RackPulse es una app de escritorio para Windows que documenta infraestructura de red: locales, plantas, salas, racks, patch panels, rosetas, equipos finales, redes y planos. Su objetivo observable es responder «¿a dónde llega este puerto?» sin recorrer cables a mano. Al pasar el cursor por un puerto de un rack, muestra la cadena física completa (equipo → patch panel → roseta → equipo final) y avisa de dónde se corta. **[Hecho]** `ADR-002` fija el hover < 16 ms y la carga < 500 ms como objetivos del producto. La estética es minimalista, inspirada en Ubiquiti UniFi.

## Público y roles

| Elemento | Qué consta | Fuente |
|---|---|---|
| Roles de usuario | `Owner`, `Admin`, `Technician`, `Viewer` | `Contracts/Enums.cs` |
| Permisos combinables | `View`, `EditRacks`, `EditCabling`, `EditNetworks`, `ManageUsers`, `ManageBilling`, `ImportExport` | `Contracts/Enums.cs` |
| Ámbito en cascada | `Global/Organization → Site → Floor → Room → Rack → Device` | `Contracts/Security/SecurityContracts.cs` |
| Multi-organización | Organizaciones (tenants) con selector en el shell y datos aislados por organización | `Data/Organizations/`, `Views/Organizations/` |
| Sesión | Local. Al arrancar se abre sesión con el primer administrador activo (no hay muro de login); se puede cambiar de usuario, con contraseña PBKDF2 local | `ICurrentUserService`, `Data/Security/` |
| Invitaciones | Enlace `rackpulse://invite?token=…`, caduca a 7 días, reenvío y `mailto:` | `Data/Users/SqliteUserInvitationService.cs` |

**[Suposición]** Público objetivo: técnicos y administradores de redes de pymes con varios locales (el seed incluye oficinas y hostelería: `ORC-236`). Ningún documento define personas ni mercado.

### Decisión de producto: un solo usuario (2026-12-02)

RackPulse es una aplicación de **un solo usuario**, instalable en varias máquinas. Cada instalación tiene su propia base de datos local.

- Los usuarios, roles, organizaciones e invitaciones que existen en el código organizan el trabajo, pero **no son una frontera de seguridad entre personas**: quien usa la máquina tiene acceso a todo.
- Consecuencia para la seguridad: los hallazgos sobre sesión, contraseñas de demostración y elevación de roles pasan a ser informativos. Siguen contando los que no dependen de varios usuarios: archivos importados, rutas de archivo, red saliente y puntos de entrada de diagnóstico. Detalle en `docs/quality.md`.
- No hay sincronización entre máquinas. Para llevar los datos de una a otra se usa la exportación e importación.

## Flujos críticos implementados

### 1. Trazabilidad física al pasar el cursor por un puerto (flujo central)

- **Entrada:** el cursor sobre un puerto en `RackDetailPage` (`Views/RackDetailPage.xaml`, `ViewModels/RackDetailViewModel.cs`).
- **Acción:** `RackCanvas` busca la traza precalculada del rack (un único `GetTracesForRackAsync` al abrir) y abre un solo `PortTraceTooltip`. Resalta el puerto y su pareja en el patch panel.
- **Resultado:** hasta 4 saltos `RackDevice → PatchPanel → WallOutlet → Endpoint`, con IP/MAC/VLAN/PoE. El cierre es diferido (80 ms) y el tooltip es interactivo.
- **Motor:** `Core/Traceability/` (`TraceabilityGraphService`, `TraceChainResolver`, `PortTraceDtoBuilder`). Recorrido iterativo, bidireccional, con detección de ciclos. Orientación canónica: equipo activo → paneles → roseta → equipo final.
- **Cadena incompleta** (`TraceCompleteness`, aviso en banda del tooltip):

| Estado | Aviso mostrado (`TraceResolutionResult.BuildWarning`) | Cuándo ocurre en el motor |
|---|---|---|
| `Complete` | ninguno | Termina en equipo final o en otro puerto de equipo activo |
| `Free` | sin cadena | Puerto sin cable |
| `MissingPatchCord` | «Sin latiguillo hacia switch» | Hay cadena hacia el usuario pero ningún equipo activo en el extremo del rack |
| `NoWallOutlet` | «Puerto de patch panel sin roseta» | La cadena termina en un patch panel |
| `NoEndpoint` | «Roseta sin equipo conectado» | La cadena termina en una roseta |

- Estados ricos adicionales del motor (`TraceChainStatus`): `LinkDown`, `Broken` (arista huérfana o ramificación imposible), `Cycle`, `NotFound`. **[Hecho]** El contrato `TraceCompleteness` documenta `MissingPatchCord` como «falta el latiguillo entre panel y roseta», pero el motor lo emite con la semántica de la tabla; la tabla refleja el código.
- Fuera del rack, la traza de un puerto suelto se pide con `GetTraceAsync` (Recursos → Puertos). La galería de 8 casos (`Views/Dev/TooltipGalleryPage`) no tiene entrada de navegación visible; solo la usa AutoVerify.

### 2. Cableado y validación topológica

- Alta de conexión con diálogo (`Dialogs/PortWiringDialog`), clic derecho en puerto y arrastrar puerto a puerto en el editor de rack (`Views/Racks/RackEditorPage`, `Controls/Rack/`, `Core/Connections/PortDragWiringCoordinator`).
- Validación previa (`Core/Validation/TopologyValidator`). Errores bloqueantes: una conexión por puerto y cara, RJ45 ≠ SFP+, bucles entre patch panels, roseta con un solo cableado y un solo equipo final, solapes y límites de U. Avisos: PoE sobre puerto sin PoE o presupuesto superado, IP/MAC duplicada.

### 3. Locales → plano → rack en plano → editor de rack

- `SitesMapPage` (mapa), `FloorPlanPage`, `FloorPlanEditorPage` (salas, escala, cableado UTP en L, undo/redo, paleta de dispositivos), `RackOnPlanPage`, `RackEditorPage` (frontal/trasero).
- Carga de plano (imagen/PDF), calibración de escala `PxPerMeter`, lienzo infinito, salas rectángulo/polígono, sala `DEFAULT` reservada.

### 4. Búsqueda global y paleta de comandos

- Ctrl+K enfoca la búsqueda global (agrupada); el prefijo `>` o Ctrl+Shift+P lista acciones (navegar, apariencia, organización, crear, exportar, sesión). `MainWindow.xaml(.cs)`, `Core/CommandPalette/`.

### 5. Informes y exportación

- PDF de sitio, planta, sala y rack (QuestPDF + QR) · CSV de listados (`;`, BOM, anti-inyección de fórmulas, máx. 10.000 filas) · lista de materiales (BOM) del rack · PNG del rack · JSON versionado de infraestructura con vista previa de importación. Rutas: `Data/Reports/`, `Data/Export/`, `Views/RackDetailPage.{Pdf,Bom,PngExport}.cs`.

## Capacidades por área

Estado: **impl.** = lógica real con persistencia SQLite · **parcial** · **maqueta**.

| Área | Qué hace hoy | Estado | Evidencia |
|---|---|---|---|
| Trazabilidad y tooltip | Cadena multi-salto, 5 estados + `LinkDown/Broken/Cycle` | impl. | `Core/Traceability/`, `Controls/Tooltip/` |
| Racks (lista, detalle 42U, editor) | Render con composición, zoom, panel lateral, BOM, PNG, PDF | impl. | `Views/RackDetailPage*`, `Controls/Chassis/` |
| Rosetas y Equipos finales | Listados con filtro, selección y panel de traza | impl. | `Views/OutletsPage`, `Views/EndpointsPage` |
| Locales y mapa | Mapa OSM en WebView2, pin ajustable, tarjeta con notas, geocodificación | impl. | `Controls/Map/MapLibreHost.cs`, `Assets/Map/` |
| Planos | Dibujo de salas, escala, cableado, undo/redo, rotación, duplicado | impl. | `Views/Sites/FloorPlanEditorPage.*` |
| Mobiliario y arquitectura en planos (ORC-268) | Catálogo de 26 elementos (puertas, ventanas, pilares, escaleras, tabiques, barras, mesas, sillas, mostradores, etc.) en el modo «Mobiliario» de la paleta; colocar, mover, girar, voltear, redimensionar, ordenar, bloquear y borrar con deshacer/rehacer; capa ocultable; incluido en JSON, PDF y PNG | impl. | `Contracts/Catalogs/FurnitureCatalog.cs`, `Controls/FloorPlan/FurnitureLayer.cs`, `Data/Commands/SqliteWorkspaceCommandService.Furniture.cs` |
| Paredes curvas y grosores en planos (Editor de planos v2) | Paredes rectas o en arco circular (barrido −180°…180°) con grosor real en cm (presets 8/10/15/25/35), altura y tipo (macizo, tabique, acristalado); herramientas **W** (recta) y **C** (curva) con acople a vértices y paredes (Mayús: pasos de 15°; Alt: sin snap); edición directa de extremos y tirador de curvatura; panel contextual con ángulo, radio, longitud, dividir, duplicar estilo y eliminar; leyenda de grosores; deshacer/rehacer; incluido en JSON | impl. | `Core/FloorPlan/WallGeometry.cs`, `Controls/FloorPlan/WallLayer.cs`, `Controls/FloorPlan/WallDrawingLayer.cs`, `Data/Commands/SqliteWorkspaceCommandService.Walls.cs` |
| Fusión de salas (ORC-267) | Une dos o más salas que se tocan o solapan en una sola (contorno limpio, sin huecos); la sala base conserva su identidad y recibe racks, rosetas y mobiliario; un solo paso de deshacer/rehacer; la sala `DEFAULT` nunca se fusiona. Las salas tienen además código y notas | impl. | `Core/Geometry/RoomUnion.cs`, `Dialogs/RoomMergeDialog.xaml`, `Data/Commands/SqliteWorkspaceCommandService.RoomMerge.cs` |
| Jerarquía | Mover sala/planta/sitio a otro padre; persona responsable heredada | impl. | `Data/Hierarchy/`, `Contracts/Hierarchy/` |
| Redes | LAN/VLAN, WLAN, asignación de puertos en plano | impl. | `Views/Networks/` |
| Descubrimiento de red (ORC-257) | Barrido ICMP/ARP en segundo plano por subred, no modal; propuestas revisables (alta, actualización de IP/MAC, conflicto) que solo cambian lo que el usuario acepta; indicador pasivo en el menú Redes | impl. | `Views/Networks/DiscoveryProposalsPage.xaml`, `Data/Discovery/` |
| Importación de topología SNMP + LLDP (ORC-258) | Perfiles SNMP v1/v2c (community cifrada, nunca visible), IP de gestión por equipo, importación en segundo plano y contraste con lo documentado: enlace nuevo, puerto distinto, VLAN distinta, vecino sin documentar, enlace no observado y equipo localizado, siempre como propuestas revisables (solo enlace nuevo y VLAN se aceptan con un clic). SNMPv3 fuera de alcance | impl. | `Core/Snmp/`, `Core/Discovery/TopologyDiffEngine.cs`, `Data/Snmp/`, `Dialogs/SnmpProfilesDialog.xaml` |
| Etiquetas (ORC-259) | Catálogo de etiquetas por organización con color (lista cerrada de tokens del tema), asignables a equipos, locales y redes/VLAN desde sus diálogos de edición (`TagPicker`, con gestión del catálogo). Filtro por chips (AND) y `#etiqueta` en Recursos (Locales y Dispositivos, con columna «Etiquetas») y Redes; en Ctrl+K, `#etiqueta`, `tag:x` o `etiqueta:x` filtran equipos, locales y redes (nueva categoría «Redes») y escribir `#` sugiere las etiquetas. | impl. | `Controls/Tags/`, `Data/Services/SqliteTagService.cs`, `Core/Tags/TagQuery.cs` |
| Recursos | 6 pestañas con filtro, acciones por fila, exportación CSV/PDF | impl. | `Views/Resources/`, `Data/Export/SqliteResourceExportService.cs` |
| Actividad / Logs | Registro de escrituras filtrable con paginación | impl. | `Views/Activity/`, `Data/Services/ActivityRecorder.cs` |
| Librería de dispositivos | Plantillas con editor de caras, aviso de impacto | impl. | `Views/Library/`, `Controls/Library/` |
| Proyectos | Listado y detalle vinculados a sitios | impl. | `Views/Projects/` |
| Usuarios y permisos | Alta, roles, ámbito, invitaciones, bloqueo de UI por permiso | impl. | `Views/Users/`, `Data/Security/` |
| Organizaciones | CRUD y selector en el shell | impl. | `Views/Organizations/`, `Data/Organizations/` |
| Esquema de nombres | Reglas por categoría y organización | impl. | `Core/Naming/`, `Data/Naming/` |
| Configuración | Tema claro/oscuro/automático, idioma, mapa (plantilla de teselas), importar/exportar JSON | impl. | `Views/Settings/` |
| i18n | es-ES y en-US en UI, PDF y CSV (455 claves en cada `.resw`) | parcial | `Strings/`; `BillingPage.xaml` no usa `x:Uid` y `BillingText` fija textos en español |
| Pagos y suscripciones | Clientes, suscripciones y facturas persistidos, con permiso `ManageBilling`. **Sin pasarela, sin tarjetas, sin cobro real** | parcial | `Views/Billing/`, `Data/Commands/SqliteWorkspaceCommandService.Billing.cs` |
| Diagnóstico (`PerfProbe`, AutoVerify) | Solo con `RACKPULSE_PERF=1` / `RACKPULSE_AUTO_VERIFY=1` | impl. (interno) | `Diagnostics/` |

**[Hecho]** Billing fue una maqueta en la Fase 1 (los comentarios de `BillingPage.xaml` y `CustomerCardPanel.xaml` siguen diciendo «maqueta sin pasarela»). Hoy persiste datos, pero no cobra. Los `NotImplemented` de P3-0 ya no existen en el código: Organizaciones, Invitaciones, Mover, Nombres y Exportación de recursos están implementados.

## Fuera de alcance / no implementado

- Pasarela de pago, captura o almacenamiento de tarjetas (`ADR-002 §10`, comentarios de Billing).
- Mapbox: descartado a propósito (`MapTileTemplateValidator`, `maplibre-host.js`). Solo teselas raster.
- Telemetría de red en vivo: no existe (la importación SNMP/LLDP de ORC-258 es una lectura puntual bajo demanda, sin monitorización ni SNMPv3). El descubrimiento ICMP/ARP (ORC-257) solo propone altas y correcciones de IP/MAC; no monitoriza. El estado del puerto es *documentado* (ORC-271), no telemetría: Libre, Conectado, Incompleto (antes «Caído»; cable sin cadena completa), Planificado (cable planificado), Averiado (cable anotado como averiado por un técnico) y Deshabilitado (manual). Se deriva del cableado, con precedencia Averiado > Planificado > Incompleto > Conectado. La telemetría SNMP en vivo es ORC-272 y queda fuera de alcance.
- Sincronización multiusuario, servidor o nube: no existe. Los «usuarios» son filas de una base local.
- Empaquetado MSIX y distribución: pospuesto (`ADR-001 §5`).
- Contraseña de la sesión por defecto: la demo siembra una contraseña por rol (`LocalPasswordHasher.DemoHashFor`). No es un modelo de seguridad para producción **[Suposición]**.

## Restricciones y decisiones técnicas vigentes

| Decisión | Detalle | Fuente |
|---|---|---|
| Plataforma | Windows 10 19041+, x64 y ARM64 | `RackPulse.App.csproj` |
| Stack | C# 12, .NET 8, WinUI 3, Windows App SDK 2.7.0, CommunityToolkit.Mvvm 8.4.0 | `RackPulse.App.csproj`, ADR-001 §6 |
| Datos | EF Core 8 + SQLite en `%LocalAppData%\RackPulse\rackpulse.db` (la app no admite otra ruta; `RACKPULSE_DB_PATH` solo la lee `dotnet ef`). 4 migraciones: `InitialCreate`, `P1SchemaUpdate`, `P3SchemaUpdate`, `UxSiteCategory` | `Data/Persistence/`, `P3-0-foundation.md` |
| Empaquetado | Sin empaquetar (`WindowsPackageType=None`), autocontenido (.NET + WinAppSDK) | `RackPulse.App.csproj`, ADR-001 §5 |
| Capas | `App → Contracts, Core, Data`. `RackPulse.Mock` ya no lo referencia la app (solo tests) | `RackPulse.App.csproj`, `App.xaml.cs` |
| Idiomas | es-ES (por defecto) y en-US, idioma por perfil | `Strings/`, `Contracts/Localization/` |
| Render del rack | Plan B activo: sprites de composición + hit-testing matemático | ADR-002 §7, `M2-11-medicion.md` |
| ADR-001 | Su sección «Prohibido en la Fase 1» (sin SQLite/EF) está **superada** por la Fase 2 (`AddSqliteData`) | `App.xaml.cs` |

### Servicios externos a los que llama la app (privacidad)

No hay telemetría, analítica ni servicios propios (búsqueda de `AppCenter|Sentry|ApplicationInsights|analytics`: sin resultados). Todo lo demás es local. Hay tres destinos de red externos y un barrido local, todos opcionales y activados por el uso de una función (el descubrimiento ORC-257 envía ICMP/ARP únicamente a la subred elegida por el usuario):

| Destino | Quién llama | Cuándo | Qué sale |
|---|---|---|---|
| `https://unpkg.com/maplibre-gl@4.7.1/…` (CSS y JS) | WebView2 en `Assets/Map/maplibre-host.html` | Al abrir Locales | Petición HTTP estándar (IP, User-Agent de WebView2). Si falla, hay modo de respaldo esquemático |
| `https://tile.openstreetmap.org/{z}/{x}/{y}.png` (por defecto) u otra plantilla `https` definida en Configuración | WebView2 (`maplibre-host.js`) | Al ver el mapa | Coordenadas de teselas del área visible. Sin precarga |
| `https://nominatim.openstreetmap.org/search` | `HttpClient` en `Data/Geocoding/NominatimGeocodingService.cs` | Al buscar una dirección en el diálogo de local | **El texto de la dirección escrita**. Máx. 1 petición cada 1,1 s, caché 15 min, El User-Agent identifica la app e incluye la URL del repositorio del proyecto en GitHub |

Además, `mailto:` (invitaciones) y los enlaces de atribución se abren con el sistema (`Launcher`); no son llamadas de la app. Los estilos `demotiles.maplibre.org` aparecen solo como valor heredado en datos y ajustes; el JS actual usa solo teselas raster.

## Suposiciones y decisiones pendientes

| # | Tema | Tipo | Nota |
|---|---|---|---|
| 1 | Público objetivo y mercado | Suposición | Sin documento. Ver «Público y roles» |
| 2 | Barrido manual de hover con ratón físico (60 s, zoom 1 y 0,5) | Pendiente | `M2-11-medicion.md §9`, punto 1. Cubierto con `SendInput` automático |
| 3 | Empaquetado y distribución | Pendiente | ADR-001 §5: «se decide más adelante» |
| 4 | Alcance de `ORC-215` | Aclarado por el historial | `P2-0 §4` lo dejó sin alcance; `0e8b806` lo implementa como exportación PNG del rack |
| 5 | Sesión automática como administrador | Suposición | Pensada para demo y AutoVerify (`ICurrentUserService`). Cambiarla es decisión de producto |
| 6 | Futuro de Pagos | Pendiente | Sin pasarela prevista en documentos |
| 7 | Etiqueta de versión `v0.2 · M2` en el pie del shell | Dato fijo | Texto fijo en `ShellPage.xaml`; no se actualiza con releases |
| 8 | `TooltipGalleryPage` corta la 4.ª columna a 1440 px | Pendiente menor | `M2-11-medicion.md §9`, punto 4 |

- **Decidido (2026-12-02):** el modo de tema (claro, oscuro o automático) se guarda por máquina en un archivo de preferencias local, no en la base de datos.
- **Decisión pendiente:** con un solo usuario, valorar si el inicio de sesión, los roles y las contraseñas de demostración deben simplificarse o retirarse.

## Criterios de aceptación generales (ya establecidos)

| Criterio | Umbral | Último resultado medido | Fuente |
|---|---|---|---|
| Carga del rack de 42U (1.616 puertos) | `rack.load` < 500 ms, frío y caliente | 388 ms frío; máx. 318 ms caliente (Release x64) | ADR-002 §9, `M2-11-medicion.md §1` |
| Hover | `hover.frame` p95 < 16 ms | 14,74 ms Dark, 14,71 ms Light | ídem |
| Un solo `Popup` de tooltip | Máx. 1 abierto | 1 en 6.464 hovers | `M2-11-medicion.md §6` |
| Sin parpadeo entre puertos contiguos | Cierre diferido de 80 ms | 0 fotogramas sin tooltip | ADR-002 §5 |
| Colores de cable averiado (`RpLinkDown`) | `#FF5C5C` Dark, `#D93636` Light | Cumple | `M2-11-medicion.md §6` |
| Cambio de tema con el rack abierto | Sin recarga | 2,56 ms para 34 chasis | ídem |
| Esquema = modelo EF | 0 diferencias con el snapshot | Test `Schema_ModelMatchesLatestMigration_…` | `P2-0 §1`, `P3-0 §1` |
| Migraciones sobre datos reales | `integrity_check = ok`, `foreign_key_check` vacío | Verificado en copia de la base | `P3-0 §1` |
| Comandos sin excepciones de negocio | `CommandResult` con `CommandErrorCode` | Convención | `P3-0 §4` |

**[Hecho]** El rendimiento se midió en un portátil i5-8265U, a 1440×930 lógicos y 125 % de escala, no en el escenario de referencia de ADR-002 (1920×1080, 100 %). El margen del hover (1,3 ms) depende de la cadencia de 60 Hz.

## Mantenimiento

Actualizar este documento cuando cambie:

- el objetivo, los roles o los permisos;
- el estado de un área (por ejemplo, Pagos pasa a cobrar de verdad);
- un servicio externo (cualquier URL nueva o cambio de proveedor de mapa o geocodificación);
- un criterio de aceptación o su medición;
- una decisión técnica (plataforma, almacenamiento, empaquetado).

Los detalles técnicos y las pruebas van en `docs/architecture.md`, `docs/setup.md` y `docs/quality.md`. Revisar la tabla de capacidades en cada cierre de bloque (P*, M*, UX).
