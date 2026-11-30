# Ola P2-0 · Base técnica del Bloque P2 (ORC-213 … ORC-221)

Fecha: 2026-11-30 · Base: `main` en `9da98af` (cierre de P1).

## 1. Auditoría de esquema SQLite / EF Core

| Necesidad P2 | Entidad / columna | Estado |
|---|---|---|
| ORC-216 notas de sitio | `SiteEntity.Notes` → `Sites.Notes TEXT NULL` | Existe desde `InitialCreate` |
| ORC-218 color de cable | `ConnectionEntity.Color` → `Connections.Color TEXT(32) NULL` | Existe desde `InitialCreate` |
| ORC-218 tipo de cable | `ConnectionEntity.Kind` (`PatchCable` / `StructuredCabling` / `UserDrop`) → `Connections.Kind TEXT(32)` + `IX_Connections_Kind` + `CK_Connections_Endpoints` | Existe desde `InitialCreate` |
| ORC-219 uso de plantilla | `DeviceEntity.TemplateId` → `Devices.TemplateId` + `IX_Devices_TemplateId` (FK `SET NULL`) | Existe desde `InitialCreate` |

**Conclusión: no hace falta migración `P2SchemaUpdate`** y no se ha creado ninguna (ni vacía).
Verificado:

- Test `P2FoundationTests.Schema_ModelMatchesLatestMigration_NoP2MigrationNeeded`: `IMigrationsModelDiffer`
  entre el snapshot y el modelo actual → **0 diferencias**; columnas presentes vía `pragma_table_info`.
- Copia temporal de `%LocalAppData%\RackPulse\rackpulse.db` (+ `-wal`/`-shm`): `PRAGMA integrity_check` = `ok`,
  `PRAGMA foreign_key_check` = vacío, historial `InitialCreate` + `P1SchemaUpdate`, 4 sitios, 299 conexiones
  (106 PatchCable, 106 StructuredCabling, 87 UserDrop), todas con `Color = NULL`.

Hallazgo para ORC-218: `PortWiringDialog` (ComboBox editable `ColorCombo`) guarda **nombres en español**
(«Azul», «Rojo»…) o texto libre, no hex. `ConnectionVisualHelper.TryNormalizeColor` los acepta además de
`#RRGGBB` / `#AARRGGBB`; cualquier otro valor cae al fallback por tipo/estado.

## 2. Comandos de sitio (ORC-216)

`ISiteCommandService` (en `Contracts/Commands/IWorkspaceCommandService.cs`, implementado por
`SqliteWorkspaceCommandService`) **ya cubre todo**: no se ha añadido ningún método.

- Editar notas: `UpdateSiteAsync(SiteId, SiteDraft, ct)` — `SiteDraft.Notes` se limpia con `CommandGuard.Clean`.
  Permiso `EditRacks` con alcance `ResourceScopeTarget.Of(siteId)`; registra Actividad. `SiteDto.Notes` ya se lee.
- Borrar: `DeleteSiteAsync(SiteId, bool force = false, ct)` — `InUse` si hay racks/rosetas colocados y no `force`;
  permiso `EditRacks` sobre el sitio; cascada plantas → salas/tendidos/asignaciones; invalida el grafo.

## 3. Contratos y helpers creados

| ORC | Tipo | Ubicación |
|---|---|---|
| 213 | `CsvExportEntityKind`, `CsvExportOptions` (`MaxRows = 10_000`, `IncludeUtf8Bom = true`, `Delimiter = ';'`), `CsvExportResult`, `ICsvExportService` | `src/RackPulse.Contracts/Export/CsvExportContracts.cs` |
| 213/214 | `CsvDocumentBuilder` (RFC 4180, BOM, truncado, anti-inyección de fórmulas, nombre de archivo seguro) | `src/RackPulse.Core/Export/CsvDocumentBuilder.cs` |
| 214 | `RackBomDto`, `RackBomDeviceGroupDto`, `RackBomConnectionSummaryDto`, `RackBomMediumBreakdownDto`, `IRackBomService` | `src/RackPulse.Contracts/Reports/RackBomContracts.cs` |
| 216 | `DeepLinkTarget`, `RackPulseDeepLink` | `src/RackPulse.Contracts/Navigation/RackPulseDeepLink.cs` |
| 216 | `RackPulseUriParser` (`TryParse(string/Uri)`, `Build`, `BuildUri`) | `src/RackPulse.Core/Navigation/RackPulseUriParser.cs` |
| 217 | `GeoBoundingBox`, `GeocodingResultDto`, `GeocodingSearchResponse` (`Empty`, `Offline(...)`), `IGeocodingService` | `src/RackPulse.Contracts/Geocoding/GeocodingContracts.cs` |
| 218 | `ConnectionVisualHelper`, `ConnectionVisualStyle`, `ConnectionVisualTheme`, `ConnectionColorSource` | `src/RackPulse.Core/Connections/ConnectionVisualHelper.cs` |
| 219 | `TemplateImpactDeviceDto`, `TemplateImpactSummaryDto` (`HasImpact`) | `src/RackPulse.Contracts/Dtos/LibraryDtos.cs` |
| 219 | `IDeviceLibraryService.GetTemplateImpactAsync(DeviceTemplateId, ct)` — implementado en `SqliteDeviceLibraryService` y `MockDeviceLibraryService` | `Contracts/Services`, `Data/Services`, `Mock` |

Convención: se usan los IDs fuertes del repo (`RackId`, `DeviceTemplateId`) en lugar de `Guid` crudo.

## 4. Mapa de archivos por ola

**Reservados a la integración central de cada ola** (un único worker de integración los toca, al final):
`src/RackPulse.App/App.xaml.cs`, `src/RackPulse.Data/DependencyInjection/ServiceCollectionExtensions.cs`,
`src/RackPulse.Mock/ServiceCollectionExtensions.cs`, `src/RackPulse.App/RackPulse.App.csproj`,
`src/RackPulse.Data/RackPulse.Data.csproj`, `src/RackPulse.App/Services/NavigationService.cs` / `INavigationService.cs`,
`src/RackPulse.App/Views/ShellPage.xaml(.cs)` y `Themes/UniFiTheme.xaml`.

### Ola P2-A

- **ORC-213 CSV**: nuevo `src/RackPulse.Data/Export/SqliteCsvExportService.cs` (+ `Mock/MockCsvExportService.cs`);
  nuevo helper UI `src/RackPulse.App/Services/CsvExportUiHelper.cs` (patrón de `PdfExportUiHelper` + `FileSavePicker`);
  botones en `Views/Resources/ResourcesPage.xaml(.cs)`, `Views/RacksPage.xaml(.cs)`, `Views/Networks/NetworksPage.xaml(.cs)`,
  `Views/Networks/WlanPage.xaml(.cs)`, `Views/Users/UsersPage.xaml(.cs)`, `Views/Activity/ActivityPage.xaml(.cs)`.
- **ORC-214 BOM**: nuevo `src/RackPulse.Data/Reports/SqliteRackBomService.cs` (usa `CsvDocumentBuilder`);
  acción en un parcial nuevo `src/RackPulse.App/Views/RackDetailPage.Bom.cs` + botón en `RackDetailPage.xaml`
  (único archivo compartido con otras tareas de rack → coordinar con P2-C si toca `RackDetailPage.xaml`).
- **ORC-215**: alcance no especificado en este encargo; no se ha creado contrato. Asignar archivos al definirlo.
- **ORC-219 impacto de plantilla**: contrato e implementación ya hechos; UI en
  `ViewModels/Library/DeviceLibraryViewModel.cs`, `ViewModels/Library/DeviceTemplateEditorViewModel.cs`,
  `Controls/Library/DeviceTemplateEditorDialog.xaml(.cs)` (aviso antes de guardar/borrar) y
  `Views/Library/DeviceLibraryPage.xaml(.cs)`.

### Ola P2-B

- **ORC-216 URI y sitio**: la app es *unpackaged* (`WindowsPackageType=None`), así que el protocolo se registra en
  `HKCU\Software\Classes\rackpulse` (nuevo `src/RackPulse.App/Services/ProtocolRegistration.cs`) y la activación llega
  por argumentos/`AppInstance` → **`App.xaml.cs` (reservado)** + nuevo `Services/DeepLinkRouter.cs` que llama a
  `INavigationService` (**reservado**). Notas/borrado de sitio: `Dialogs/SiteEditDialog.xaml(.cs)`,
  `ViewModels/Sites/SitesMapViewModel.cs`, `Views/Sites/SitesMapPage.xaml(.cs)`, `Services/SiteStructurePresenter.cs`.
- **ORC-217 geocodificación**: nuevo `src/RackPulse.Data/Geocoding/NominatimGeocodingService.cs` (HttpClient propio,
  User-Agent genérico de la app, 1 req/s, caché, `Offline(...)` sin red) + `Mock/MockGeocodingService.cs`;
  UI en `Dialogs/SiteEditDialog.xaml(.cs)` (**compartido con ORC-216** → misma persona o secuencial).
- **ORC-220 breadcrumbs en `PortWiringDialog`**: el diálogo solo recibe `WiringSource` (título/subtítulo) y
  `RackDetailDto` no trae sitio/planta/sala. Falta la ruta: añadir `string? LocationPath` a `WiringSource`
  (`Dialogs/PortWiringDialog.xaml.cs`, factorías `ForPort/ForOutlet/ForEndpoint`) y un `TextBlock` encima de
  `SourceTitleText` en `Dialogs/PortWiringDialog.xaml`. La ruta se resuelve con `ISiteQueryService` (racks →
  `FloorId`/`RoomId`) en los tres llamadores: `Views/RackDetailPage.Actions.cs:191`, `Views/OutletsPage.xaml.cs:112`,
  `Views/EndpointsPage.xaml.cs:112`. Para los destinos del catálogo: `Dialogs/WiringCatalog.cs`.

### Ola P2-C

- **ORC-218 estilo/color**: consumir `ConnectionVisualHelper.Resolve(...)` en un conversor nuevo
  `src/RackPulse.App/Controls/Ports/ConnectionBrushFactory.cs` (ARGB → `SolidColorBrush`, `DashArray` →
  `DoubleCollection`, tema desde `IThemeService`); dibujado en `Controls/FloorPlan/CableRoutingLayer.cs`
  (`BrushFor`), `Controls/Tooltip/TraceHopPresenter.cs` / `PortTraceTooltip.xaml` y la ficha de conexión del
  rack. Opcional: normalizar al guardar en `Dialogs/PortWiringDialog.xaml.cs:280` (**compartido con ORC-220** → P2-B
  primero, P2-C rebasa).
- **ORC-221 drag-and-drop puerto a puerto**: `ChassisBase` solo expone `PortHoverStarted/Ended`; falta un evento de
  arrastre (`PortDragStarted` / `PortDropped` con `PortId` origen/destino) en `Controls/Chassis/ChassisBase.cs`, y
  enrutarlo en `Controls/RackEditor/RackFaceEditorCanvas.cs` (hoy solo `TemplateDropped`) y
  `Views/Racks/RackEditorPage.xaml.cs` + `ViewModels/Racks/RackEditorViewModel.cs`. **No falta contrato de servicio**:
  validación previa con `ITopologyValidationService.ValidateConnectionAsync(ConnectionValidationRequest)`, alta con
  `IConnectionCommandService.CreateConnectionAsync(CreateConnectionCommand)` (permisos vía `PermissionGate` dentro
  del servicio, invalidación del grafo ya incluida); UI de permisos con `Services/PermissionUiHelper.cs`.
