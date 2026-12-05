# Código y arquitectura

Estado real del código. Si algo no está verificado en el código, se marca como suposición.
Producto: [PRODUCT.md](../PRODUCT.md). Diseño visual: [docs/design.md](design.md).

## 1. Stack real

Versiones leídas de los `.csproj`.

| Elemento | Valor | Dónde |
|---|---|---|
| Lenguaje | C# 12 (`LangVersion` 12), `Nullable` y `ImplicitUsings` activos | todos los proyectos |
| TFM librerías y tests | `net8.0` | Contracts, Core, Data, Mock, Tests |
| TFM app | `net8.0-windows10.0.19041.0` (mínimo 10.0.19041.0) | `RackPulse.App.csproj` |
| Plataformas app | `x64` y `ARM64` (RID `win-x64` / `win-arm64`) | `RackPulse.App.csproj` |
| UI | WinUI 3, `Microsoft.WindowsAppSDK` 2.7.0 | App |
| MVVM | `CommunityToolkit.Mvvm` 8.4.0 | App |
| DI | `Microsoft.Extensions.DependencyInjection` 8.0.1 (App, Tests); `.Abstractions` 8.0.2 (Mock) | App, Mock, Tests |
| ORM | `Microsoft.EntityFrameworkCore.Sqlite` 8.0.34 | Data, Tests |
| Herramientas EF | `Microsoft.EntityFrameworkCore.Design` 8.0.34 (`PrivateAssets=all`) | Data |
| PDF | `QuestPDF` 2026.9.2 (licencia Community en código) | Data |
| QR | `QRCoder` 1.9.0 | Data |
| Tests | `xunit` 2.9.3, `xunit.runner.visualstudio` 2.8.2, `Microsoft.NET.Test.Sdk` 17.12.0 | Tests |

Empaquetado: app sin empaquetar (`WindowsPackageType=None`, sin MSIX) y autocontenida.
Lleva el runtime de Windows App SDK (`WindowsAppSDKSelfContained=true`) y el de .NET 8 (`SelfContained=true`).
Motivo (comentario del `.csproj` y ADR-001 §5): la máquina de desarrollo solo tenía el runtime de .NET 10.

## 2. Mapa de código

### Grafo de dependencias (`ProjectReference`)

```
RackPulse.App ──► Contracts
      ├─────────► Core ───► Contracts
      └─────────► Data ───► Contracts, Core
RackPulse.Mock ─► Contracts
RackPulse.Tests ► Contracts, Core, Data, Mock
```

`RackPulse.App` ya no referencia `RackPulse.Mock` (comentario en el `.csproj`, ORC-194).
`Mock` solo lo usan los tests.

### Proyectos

| Proyecto | Contiene |
|---|---|
| `src/RackPulse.Contracts` | Interfaces de servicio, DTOs `record`, IDs fuertes (`Ids.cs`), `Enums.cs`. Sin lógica de datos. |
| `src/RackPulse.Core` | Lógica pura sin UI ni EF: geometría, trazabilidad, validación, utilidades. |
| `src/RackPulse.Data` | EF Core + SQLite, entidades, migraciones, repositorios, servicios, semilla, export/import, PDF. |
| `src/RackPulse.Mock` | Implementaciones en memoria de los contratos (`AddMockData()`). Heredado de la Fase 1. |
| `src/RackPulse.App` | Aplicación WinUI 3: vistas, ViewModels, controles, diálogos, diagnósticos. |
| `tests/RackPulse.Tests` | xUnit. SQLite `:memory:` o archivo temporal, más el mock. |

### `RackPulse.Contracts`

| Carpeta | Contenido |
|---|---|
| `Services/` | Consultas: `IRackQueryService`, `ISiteQueryService`, `INetworkService`, `IPortTraceTooltipService`, etc. |
| `Commands/` | Comandos de escritura (`I*CommandService`) y `CommandResult` / `CommandErrorCode`. |
| `Dtos/` | DTOs por módulo (racks, sitios, red, biblioteca, proyectos, usuarios, ajustes...). |
| `Security/` | Contratos de sesión y permisos (`ICurrentUserService`, `IPermissionService`). |
| `Organizations/`, `Users/` | Organización activa; invitaciones. |
| `Localization/`, `Naming/`, `Hierarchy/` | Idioma; reglas de nombres; mover en la jerarquía. |
| `Export/`, `Reports/`, `Geocoding/` | JSON, CSV, PDF y geocodificación. |
| `Search/`, `CommandPalette/`, `Navigation/`, `Validation/`, `Catalogs/`, `Resources/` | Búsqueda global, paleta, enlaces `rackpulse://`, validación, catálogos. |
| `Discovery/` | ORC-257/258: contratos `INetworkDiscoveryService` e `ISnmpTopologyImportService`, enums, DTO de propuestas y de perfiles SNMP (sin community en lectura). |
| `Tags/` | ORC-259: `ITagService`, `TagId`, `TagDto`/`TagRefDto`/`TagDraft` y la lista cerrada de tokens de color (`TagColorTokens`). `DeviceRowDto`, `SiteDto` y `NetworkDto` llevan `Tags` opcional al final. |

### `RackPulse.Core`

| Carpeta | Contenido |
|---|---|
| `Traceability/` | Grafo en memoria (`GraphIndex`), resolución de cadenas, `GraphPortTraceTooltipService`. |
| `Validation/` | Reglas de topología (PoE, IP, MAC). |
| `Discovery/` | ORC-257: lógica pura del descubrimiento (`CidrExpander`, `DiscoveryProposalPlanner`, `DiscoveryLimits`, interfaces `IArpPingProbe` / `IOuiLookupService`) y ORC-258: `PortNameMatcher`, `TopologyDiffEngine` (contraste puro sobre `GraphIndex`). |
| `Snmp/` | ORC-258: cliente SNMP v1/v2c propio en C# puro (`BerReader`/`BerWriter`, `SnmpMessage`, `SnmpClient`, `SnmpWalker`, `SnmpOids`, `ISnmpTransport`). SNMPv3 queda fuera de alcance. |
| `Tags/` | ORC-259: `TagQuery`, analizador puro de `#etiqueta`, `tag:` y `etiqueta:` (AND, sin mayúsculas ni diacríticos) compartido por Ctrl+K, Recursos y Redes. |
| `Geometry/`, `Canvas/` | Matemática de planos, salas y lienzo infinito; deshacer/rehacer de planos. |
| `Connections/` | Estilo de cables y arrastre de cableado. |
| `CommandPalette/`, `Navigation/`, `Naming/`, `Export/`, `Maps/`, `Sites/`, `Collections/` | Paleta (Ctrl+K), parser de URI, formato de nombres, CSV, plantillas de mapa, localizador de plano. |

### `RackPulse.Data`

| Carpeta | Contenido |
|---|---|
| `Persistence/` | `RackPulseDbContext`, `RackPulseDbPaths`, `RackPulseDatabaseInitializer`, `RackPulseDbContextFactory` (design-time), `P1/P3/UxDataUpgrade`. |
| `Entities/`, `Configurations/` | Entidades y mapeo EF (`IEntityTypeConfiguration`). |
| `Migrations/` | Migraciones EF Core y `RackPulseDbContextModelSnapshot`. |
| `Repositories/` | Repositorios de infraestructura física. |
| `Services/`, `Commands/` | Consultas (`Sqlite*Service`) y comandos de escritura con permisos (`PermissionGate`). |
| `Traceability/`, `Validation/` | Fuentes SQLite para el motor de Core. |
| `Seeding/` | Semilla demo (`RackPulseDbSeeder`, `SeedIds`). |
| `Export/`, `Reports/` | JSON versionado, CSV; PDF con QuestPDF y QR. |
| `Security/`, `Users/`, `Organizations/` | Hash de contraseñas, sesión, permisos; invitaciones; organizaciones. |
| `Hierarchy/`, `Naming/`, `Localization/`, `Geocoding/` | Mover nodos, reglas de nombres, idioma de perfil e informes, Nominatim. |
| `Discovery/` | ORC-257: `SqliteNetworkDiscoveryService` (cola de fondo, propuestas), `WindowsArpPingProbe` (ICMP + `SendARP`), `StaticOuiLookupService`. |
| `Snmp/` | ORC-258: `SqliteSnmpTopologyImportService` (importación SNMP/LLDP en segundo plano, propuestas), `UdpSnmpTransport` (UDP/161), `DpapiSecretProtector` (community cifrada con DPAPI CurrentUser por `DllImport crypt32`), `SnmpProfileStore`. |
| `Services/` (etiquetas) | ORC-259: `SqliteTagService` (catálogo por organización y asignación a equipos, locales y redes; `PermissionGate`, `OrganizationScope`, `ActivityRecorder`, `WorkspaceDataVersion`) y `TagLoader` (carga en lote, una consulta por tipo). |
| `DependencyInjection/` | `AddSqliteData(...)` y métodos de arranque. |

### `RackPulse.App`

| Carpeta | Contenido |
|---|---|
| `Views/` | Páginas por módulo (`ShellPage`, `RackDetailPage`, `Sites/`, `Networks/`...). `Views/Dev/` tiene la galería de tooltips. |
| `ViewModels/` | ViewModels con CommunityToolkit.Mvvm, una carpeta por módulo. |
| `Controls/` | Controles propios: `Rack`, `Chassis`, `Ports`, `Tooltip`, `FloorPlan`, `Canvas`, `Map`... |
| `Dialogs/` | Diálogos de edición, login, invitación, importación JSON. |
| `Services/` | Servicios de UI: navegación, tema, idioma, deep links, exportación, permisos de UI. |
| `Themes/` | `UniFiTheme.xaml`, `Icons.xaml`. |
| `Strings/` | `es-ES/Resources.resw` y `en-US/Resources.resw`. |
| `Diagnostics/` | `PerfProbe`, `AutoVerifyRunner*`, `PerfReport`, `PerfSweepButton`, `NavigationPerfTracker`. |
| `Assets/` | Icono y `Map/` (copiados a la salida). |

## 3. Límites y flujo

Flujo típico de una operación:

```
Vista (XAML + code-behind) → ViewModel → interfaz de Contracts
   → Sqlite*Service / Sqlite*CommandService (Data) → RackPulseDbContext → SQLite
                         └→ motores puros de Core (trazabilidad, validación, geometría)
```

Reglas observadas:

- Las vistas y ViewModels dependen de interfaces de `Contracts`, no de tipos de `Data`.
  Excepción verificada: `App.xaml.cs` usa `RackPulse.Data.DependencyInjection` y `Persistence` (raíz de composición).
- `Core` y `Contracts` no dependen de EF ni de WinUI.
- Los servicios de `Data` son singleton y abren un `DbContext` corto por operación (`IDbContextFactory`).
- Los comandos devuelven `CommandResult` en vez de lanzar por errores de negocio (convención de P3-0).
- Cada escritura relevante pasa por `PermissionGate` y se registra con `ActivityRecorder`.

### Composición de servicios (DI)

- Único lugar: `App.ConfigureServices()` en `src/RackPulse.App/App.xaml.cs`.
- Hoy registra **solo SQLite**: `services.AddSqliteData(PerfDatabasePath)`. No hay `AddMockData()` ni selector mock/SQLite en la app.
- Con `RACKPULSE_PERF=1` usa un archivo aparte, `rackpulse-perf.db`, para no mezclar datos de medición con los reales.
- Además registra `NavigationService`, `ThemeService`, `LocalizationService`, ViewModels (transitorios, `ShellViewModel` singleton), `DeepLinkRouter`, `CsvExportUiHelper` y la paleta de comandos (`AddCommandPalette()`).
- Arranque: el constructor lanza en el pool de hilos migración, semilla, organización activa e idioma. `OnLaunched` espera ese `Task`, crea `MainWindow` y precarga el grafo en segundo plano (`WarmUpRackPulseCachesAsync`).

### Navegación, tema, localización

- Navegación: `NavigationService` mantiene un `Frame` y una tabla `PageKeys` → tipo de página. Se inicializa en `ShellPage`.
- Enlaces: `rackpulse://{tipo}/{guid}` y `rackpulse://invite?token=...`. `ProtocolRegistration` los registra en HKCU; `DeepLinkRouter` navega.
- Tema: `ThemeService` aplica sobre el elemento raíz el modo elegido (claro por defecto, oscuro o automático según Windows) y lo guarda en `%LocalAppData%\RackPulse\ui-preferences.json`. Reglas en `Core/Appearance/ThemeModePolicy.cs`. Recursos en `Themes/`.
- Localización: cadenas en `Strings/{es-ES,en-US}/Resources.resw`, enlazadas con `x:Uid` en XAML. `DefaultLanguage` es `es-ES`.
  Los `.resw` van al PRI y también incrustados en el ensamblado; `LocalizationService` los lee como respaldo si MRT Core no tiene PRI.
  El idioma sale de `Users.PreferredLanguage` (nulo = `es-ES`). Los informes PDF usan `ReportTextProvider` (Data).

### Diagnósticos (`src/RackPulse.App/Diagnostics/`)

| Pieza | Qué es | Cómo se activa |
|---|---|---|
| `PerfProbe` | Sonda de rendimiento con búferes circulares. No-op si está inactiva. | `RACKPULSE_PERF=1` al arrancar. |
| `PerfReport`, `PerfSweepButton`, `NavigationPerfTracker` | Informe CSV, barrido de hover y medición de navegación. | Con `PerfProbe` activa (suposición para `PerfSweepButton` y `NavigationPerfTracker`: no se leyó su condición exacta). |
| `AutoVerifyRunner*` | Recorre vistas, mide el rack `RACK-PERF-42U`, guarda capturas PNG, CSV y JSON y cierra la app. | `RACKPULSE_PERF=1` **y** `RACKPULSE_AUTO_VERIFY=1`. En ese modo no se registra el protocolo ni se navega por enlaces. |

Variables auxiliares: `RACKPULSE_CAPTURE_DIR`, `RACKPULSE_REPORT_DIR`, `RACKPULSE_WARM_OPENS`, `RACKPULSE_WINDOW_SIZE`, `RACKPULSE_SKIP_TOUR`, `RACKPULSE_SWEEP_LIMIT`. Detalle de la medición: [docs/perf/M2-11-medicion.md](perf/M2-11-medicion.md).

## 4. Datos y migraciones

- `DbContext`: `RackPulseDbContext` (`Data/Persistence/`). Proveedor SQLite, `ForeignKeys=true`, caché privada.
- Archivo en ejecución: `%LocalAppData%\RackPulse\rackpulse.db` (`RackPulseDbPaths`; la carpeta se crea si falta). En SQLite pueden aparecer `-wal` y `-shm`.
- Migraciones (en `Data/Migrations/`, ensamblado `RackPulse.Data`):

| Migración | Marca de tiempo |
|---|---|
| `InitialCreate` | 20261128161817 |
| `P1SchemaUpdate` | 20261129194855 |
| `P3SchemaUpdate` | 20261130072120 |
| `UxSiteCategory` | 20261130180656 |
| `OutletPinAngle` | 20261202090000 |
| `SiteLocationOptional` | 20261202220003 |
| `FloorSettings` | 20261202223644 |
| `Orc257NetworkDiscovery` | 20261204100653 |
| `Orc258SnmpTopology` | 20261204105014 |
| `Orc259Tags` | 20261204113901 |
| `Orc268FloorPlanFurniture` | 20261204185501 |
| `FloorPlanWalls` | 20261205112901 |

- Aplicación al arrancar (`RackPulseDatabaseInitializer.MigrateAndSeedAsync`, vía `PrepareRackPulseDatabaseAsync`):
  1. `Database.MigrateAsync()`.
  2. Semilla demo si la base está vacía (`RackPulseDbSeeder`).
  3. Ajustes de datos idempotentes, en este orden: `P1DataUpgrade` (sala `DEFAULT`, contraseñas demo), `P3DataUpgrade` (organización por defecto, backfill, 14 reglas de nombres), `UxDataUpgrade` (semilla de mapa).
- Semilla demo: dataset de la Fase 1 en `Data/Seeding/` (sitios, racks, equipos, conexiones, usuarios, proyectos).
- JSON: `SqliteInfrastructureJsonPortService` exporta e importa la infraestructura con `SchemaVersion` (actual: 1). La importación tiene análisis previo y diálogo de vista previa (`JsonImportPreviewDialog`).
- CSV y PDF: `SqliteCsvExportService`, `SqliteResourceExportService`, `PdfReportService`.
- Regla de migraciones: P2-0 y P3-0 dejan `InitialCreate` y `P1SchemaUpdate` intactas y añaden cambios solo de forma incremental. No edites migraciones ya publicadas: crea una nueva.
  P3-0 dice que "P3 no admite más migraciones"; `UxSiteCategory` es posterior a esa ola (suposición: pertenece a un trabajo de UX fuera de P3).
- `Orc257NetworkDiscovery` (ORC-257, autorizada por el coordinador) añade `DiscoveryScanRuns`, `DiscoveryProposals` (índice único filtrado `(OrganizationId, Fingerprint) WHERE Status = 0`; `Source`, `Kind` y `PayloadJson` quedan extensibles para SNMP) y `Endpoints.Vendor`. Hay 32 tablas.
- `Orc258SnmpTopology` (ORC-258) añade `SnmpProfiles` (`Id`, `OrganizationId`, `Name`, `Version`, `Port`, `TimeoutMs`, `Retries`, `CommunityProtected`; índice `(OrganizationId, Name)`) y `Devices.ManagementIp` / `Devices.SnmpProfileId` (FK `SetNull`). Reutiliza `DiscoveryScanRuns`/`DiscoveryProposals` (`Source = Snmp`; `Kind` 10-15: `NewLink`, `PortMismatch`, `VlanMismatch`, `UndocumentedNeighbor`, `DocumentedLinkNotObserved`, `EndpointLocated`). Hay 33 tablas. La exportación JSON de infraestructura no incluye perfiles SNMP.
- `Orc259Tags` (ORC-259) añade `Tags` (`Id`, `OrganizationId` FK `Cascade`, `Name` ≤48, `NormalizedName` ≤48, `ColorTokenKey` ≤64, `SortOrder`; índice único `(OrganizationId, NormalizedName)`) y los puentes explícitos `DeviceTags`, `SiteTags` y `NetworkTags` (PK `(TagId, EntidadId)`, ambas FK `Cascade`, índice por la entidad). Las redes son globales: una etiqueta pertenece a una organización y `NetworkTags` solo se lee y se edita con las etiquetas de la organización activa. Los nombres no llevan espacios, `#` ni `:` (el filtro `#etiqueta` no los admite). Con esta migración hay 37 tablas. `GlobalSearchCategory.Network = 7` (nueva categoría de Ctrl+K) y las etiquetas entran en la caché del catálogo de búsqueda, que se invalida con `WorkspaceDataVersion`. La exportación JSON no incluye etiquetas (`SchemaVersion` sigue en 1).
- `Orc268FloorPlanFurniture` (ORC-268) añade `Rooms.Code` (≤32, no nulo, `''` por defecto) y `Rooms.Notes` (≤1000, no nulo, `''`), y la tabla `FloorFurniture` (`Id`, `FloorId` FK `Cascade`, `RoomId` FK `SetNull`, `Kind` ≤32 del catálogo `Contracts/Catalogs/FurnitureCatalog` de 26 tipos, `Label` ≤128, centro `X`/`Y`, `WidthPx`/`DepthPx`, `RotationDeg`, `FlipX`/`FlipY`, `ZOrder`, `IsLocked`, sellos UTC; índices `FloorId`, `(FloorId, ZOrder)` y `RoomId`). Con esta migración hay 38 tablas. El mobiliario entra en el deshacer/rehacer del plano (`PlanUndo`, `FloorPlanSnapshotHasher`; una planta sin mobiliario conserva su huella anterior) y en la exportación JSON como lista opcional `Furniture` (`SchemaVersion` sigue en 1), PDF y PNG.
- `FloorPlanWalls` (editor de planos v2) añade la tabla `FloorPlanWalls` (`Id`, `FloorId` FK `Cascade`, `X1`/`Y1`/`X2`/`Y2` en px de plano, `SweepDeg` en [-180, 180] (0 = recta), `ThicknessCm`, `HeightM`, `Kind` ≤16 por nombre (`Solid`/`Light`/`Glass`), `SortOrder`, `Label` ≤128, sellos UTC; índices `FloorId` y `(FloorId, SortOrder)`). Con esta migración hay 39 tablas. La geometría (arco, cortes, acople) vive en `Core/FloorPlan/WallGeometry`. Las paredes entran en el deshacer/rehacer del plano (una planta sin paredes conserva su huella anterior) y en la exportación JSON como lista opcional `Walls` (`SchemaVersion` sigue en 1).
- Fusión de salas (ORC-267, sin migración): `Core/Geometry/RoomUnion` es la unión pura y determinista de contornos simples (adyacentes, solapados, en diagonal o girados, con holgura ≤ tolerancia); devuelve `Ok`, `Disjoint`, `HasHoles`, `InvalidInput` o `Degenerate` y no muta las entradas. `MergeRoomsAsync` (`SqliteWorkspaceCommandService.RoomMerge.cs`) valida, comprueba `EditRacks` por planta y sala, y en una sola transacción reasigna racks, rosetas y mobiliario de las salas absorbidas a la sala base antes de borrarlas (evita el `SetNull`). La sala `DEFAULT` nunca se fusiona.
- Un test comprueba que snapshot y modelo no difieren (`P2FoundationTests.Schema_ModelMatchesLatestMigration_NoP2MigrationNeeded`, citado en P2-0).

## 5. Seguridad y datos sensibles (descripción, sin evaluar)

- Contraseñas: `LocalPasswordHasher` usa PBKDF2-SHA256, 100 000 iteraciones, formato `PBKDF2-SHA256$iter$sal$hash`.
- Datos demo: la semilla crea usuarios con contraseñas demo por rol, documentadas en el comentario de `LocalPasswordHasher`. También se aplican a usuarios sin contraseña de bases ya existentes.
- Sesión local: `SqliteCurrentUserService`. Se abre por defecto con el administrador; hay `LoginDialog` para cambiar.
- Permisos: `SqlitePermissionService` con ámbito en cascada. `PermissionGate` en comandos y `PageGate` / `PermissionUiHelper` en UI.
- Invitaciones: `SqliteUserInvitationService`. Token único, caducidad de 7 días, reenviar rota el token, crear revoca la pendiente. Se aceptan con `rackpulse://invite?token=...` (`AcceptInvitationDialog`).
- Auditoría: `ActivityRecorder` escribe la actividad de cada operación.
- Red: `NominatimGeocodingService` consulta Nominatim/OSM para geocodificar. Los mosaicos del mapa dependen de la plantilla configurada (validada por `MapTileTemplateValidator`).
- Red (descubrimiento, ORC-257): solo con una acción explícita del usuario sobre una red. `WindowsArpPingProbe` envía ICMP (`System.Net.NetworkInformation.Ping`, 750 ms) y ARP (`iphlpapi!SendARP` por `DllImport`; solo resuelve la misma L2 y no se intenta fuera de la subred de una interfaz local). Límites: IPv4, máximo 1024 hosts por barrido (se rechaza, no se recorta), 32 sondeos en paralelo y un barrido a la vez. Corre en segundo plano (`Channel` acotado, un consumidor); la interfaz solo recibe progreso por `DispatcherQueue.TryEnqueue`, sin diálogos. Todo hallazgo es una propuesta revisable (`DiscoveryProposals`): aceptar delega en `IInfrastructureCommandService` y solo cambia los campos que el usuario confirma. La actividad registra una entrada por inicio y fin de barrido y por acción del usuario, nunca por host. Sin red real en los tests (`IArpPingProbe` falsa) ni en AutoVerify (`SimulatedArpPingProbe`).
- Red (importación SNMP/LLDP, ORC-258): solo con una acción explícita (botón «Importar topología SNMP» o un equipo concreto) y solo hacia equipos con IP de gestión y perfil SNMP. Salida: UDP/161 (puerto del perfil) con SNMP v1/v2c de solo lectura (GET, GETNEXT, GETBULK) desde un cliente propio sobre `UdpClient`; hasta 4 equipos a la vez, 10 000 filas por tabla, 60 s por equipo, una importación a la vez. En segundo plano, sin diálogos. La community se guarda solo cifrada con DPAPI CurrentUser (`CryptProtectData` por `DllImport`; otra cuenta de Windows no puede descifrarla), no aparece en actividad, propuestas, mensajes de error, `ToString()` (`[REDACTED]`) ni exportaciones, y `SnmpProfileDto` solo expone `HasCommunity`. Todo contraste (enlace nuevo, VLAN distinta, vecino sin documentar…) es una propuesta revisable; solo `NewLink` (delegando en `IConnectionCommandService`) y `VlanMismatch` (delegando en `UpdatePortAsync`) se aplican y solo al aceptar. Sin red real en los tests (`FakeSnmpTransport`) ni en AutoVerify (`SimulatedSnmpTransport`).
- La base SQLite no está cifrada (no hay configuración de cifrado en el código leído).

## 6. Decisiones

| Fuente | Decide | Estado |
|---|---|---|
| [ADR-001](adr/ADR-001-arquitectura-ui-first.md) §5 | App sin empaquetar, autocontenida | Vigente |
| ADR-001 §4, §6, §8 | Contratos asíncronos e inmutables; versiones; propiedad de archivos | Vigente (versiones: ver sección 1) |
| ADR-001 §1 y §3 | Tres proyectos y `AddMockData()` como único punto de cambio | **Superado**: ahora hay cinco proyectos y `ConfigureServices()` registra `AddSqliteData()`. El punto único de cambio sigue siendo ese método. |
| ADR-001 §2 | La UI solo conoce `IRackQueryService` e `IPortTraceTooltipService` | **Superado**: la UI usa decenas de contratos (comandos, ajustes, seguridad...). |
| ADR-001 "Prohibido en la Fase 1" | Sin SQLite ni EF | **Superado** (Fase 2, ORC-194). |
| ADR-001 §7 | Estructura de `RackPulse.App` | Parcial: hay más carpetas (`Dialogs/`, `Diagnostics/`, `Strings/`). |
| [ADR-002](adr/ADR-002-render-y-hover.md) | Render de rack, tooltip único, trazas precalculadas, protocolo de medición | Vigente como diseño de render. Sus apartados de reparto de archivos son históricos. |
| [P2-0](P2-0-foundation.md) | Auditoría de esquema, contratos y helpers de P2 | Referencia de la ola P2. |
| [P3-0](P3-0-foundation.md) | `P3SchemaUpdate`, contratos, convenciones de P3 | Referencia de la ola P3. |
| [M2-11](perf/M2-11-medicion.md) | Mediciones y Plan B del rack | Referencia de rendimiento. |

## 7. Mantenimiento

Actualiza este documento cuando cambie:

- La lista de proyectos, sus `ProjectReference` o versiones de paquetes clave.
- La composición de servicios en `App.ConfigureServices()` (por ejemplo, volver a admitir mock).
- Una migración nueva, la ruta del archivo SQLite o el orden de los ajustes de datos al arrancar.
- Variables de entorno o argumentos de diagnóstico.
- El modelo de seguridad (hash, sesión, permisos, invitaciones).
- Una decisión nueva (ADR) o la sustitución de una existente.
