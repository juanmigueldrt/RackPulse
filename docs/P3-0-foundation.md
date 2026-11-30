# Ola P3-0 · Base técnica del Bloque P3 (ORC-222 … ORC-229)

Fecha: 2026-11-30 · Base: `main` en `5e79438` (cierre de P2).

## 1. Migración `P3SchemaUpdate` (única, incremental)

`src/RackPulse.Data/Migrations/20261130072120_P3SchemaUpdate.cs` — `InitialCreate` y `P1SchemaUpdate` **intactas**.

| ORC | Cambio | Detalle |
|---|---|---|
| 229 | `Organizations` (nueva) | `Id`, `Name` (128, único), `Slug` (64, único), `Description` (512 NULL), `IsDefault` (índice único filtrado `IX_Organizations_Default`), `CreatedAtUtc`, `UpdatedAtUtc` (INTEGER sortable). Fila semilla **«Acme Industrial S.L.»** `A7C3E100-0D1F-4A2B-8C3D-000000000001` (`HasData`), insertada **antes** de la FK. |
| 229 | `Sites.OrganizationId` | `TEXT NOT NULL DEFAULT 'A7C3E100-…0001'` + `IX_Sites_OrganizationId` + FK `RESTRICT` → EF reconstruye **solo** `Sites` (copia íntegra; sin cascada a `Floors`). |
| 229 | `Racks.OrganizationId`, `Projects.OrganizationId` | `TEXT NULL` indexadas **sin FK** (mismo criterio que `Racks.RoomId`: sin reconstrucción). |
| 229 | `AppSettings.ActiveOrganizationId` | `TEXT NULL` sin FK (organización activa persistida). |
| 228 | `ResponsiblePerson` | `TEXT(128) NULL` en `Sites`, `Floors`, `Rooms`, `Devices`. |
| 225 | `UserInvitations` (nueva) | `Email`, `Name?`, `Role`, `OrganizationId?` (FK SET NULL), `Token` (128, **único**), `InvitedByUserId?` (FK SET NULL → Users), `InvitedByEmail?`, `CreatedAtUtc`, `ExpiresAtUtc`, `AcceptedAtUtc?`, `RevokedAtUtc?`, `ResentCount`, `LastSentAtUtc`, `AcceptedUserId?`. |
| 224 | `NamingSchemeRules` (nueva) | `OrganizationId?` (FK CASCADE; NULL = global), `Category` (64), `DisplayName`, `Prefix` (16), `Separator` (4), `ZeroPadding` (CK 0–6), `StartIndex` (CK ≥ 0), `Pattern?` (128), `SortOrder`, `UpdatedAtUtc`; único `(OrganizationId, Category)`. |
| 222 | `Users.PreferredLanguage` | `TEXT(16) NULL` (nulo = `es-ES`). |

Ajustes de datos idempotentes: `src/RackPulse.Data/Persistence/P3DataUpgrade.cs`, llamado desde
`RackPulseDatabaseInitializer.MigrateAndSeedAsync` tras `P1DataUpgrade`: (1) organización por defecto presente y única;
(2) backfill de sitios con organización inexistente, proyectos sin organización y racks **sin colocar** sin organización
→ organización por defecto (los racks colocados dejan `OrganizationId` nulo: manda su sitio); (3) 14 reglas globales de
nombres por defecto (`SW RT PP SRV UPS FW ACC PC AP CAM PRN EQ RACK R`) y deduplicado de globales repetidas.
`SiteEntity.OrganizationId` arranca en la organización semilla, así semilla demo, importación JSON y comandos previos
siguen insertando con FK válida.

### Verificación

- **Copia de la base real** (`%LocalAppData%\RackPulse\rackpulse.db` → `%TEMP%\rackpulse-p3-verify\`, original sin tocar,
  mismo hash): pendiente solo `P3SchemaUpdate`; tras migrar `PRAGMA integrity_check` = `ok`,
  `PRAGMA foreign_key_check` = **0 filas**; 4 sitios → Acme; conteos intactos (7 plantas, 2 racks, 10 equipos,
  299 conexiones, 5 proyectos, 5 vínculos proyecto-sitio); 0 proyectos/racks sueltos sin organización; 14 reglas;
  segundo `P3DataUpgrade` = 0 cambios.
- **Camino P1 → P3 con datos** (`P3FoundationTests.Migration_P3SchemaUpdate_UpgradesPopulatedP1Database_…`): base real
  en disco migrada a `P1SchemaUpdate`, datos insertados con SQL del esquema P1, arranque → `integrity_check` = `ok`,
  `foreign_key_check` vacío, Acme creada y `IsDefault`, sitios/proyectos/rack suelto rellenados, FK
  `Sites → Organizations` presente, idempotencia.
- Snapshot = modelo: `P2FoundationTests.Schema_ModelMatchesLatestMigration_…` sigue en 0 diferencias.
- Tests ajustados (solo recuentos): `P1FoundationTests` (pendientes ahora P1 + P3) y
  `SqliteMigrationsAndRepositoriesTests` (3 migraciones, 30 tablas).

## 2. Contratos, helpers y servicios base

| ORC | Tipos | Ubicación |
|---|---|---|
| — | `OrganizationId`, `UserInvitationId`, `NamingSchemeRuleId`; `CommandErrorCode.NotImplemented` | `Contracts/Ids.cs`, `Contracts/Commands/CommandResult.cs` |
| 229 | `OrganizationDefaults` (Id/nombre/slug semilla, `Slugify`, `InitialsOf`), `OrganizationDto`, `CreateOrganizationRequest`, `UpdateOrganizationRequest`, `IOrganizationService`, `IActiveOrganizationContext`, `ActiveOrganizationChangedEventArgs` | `Contracts/Organizations/OrganizationContracts.cs` |
| 229 | `SqliteOrganizationService` (lecturas + activa persistida **reales**; CRUD = `NotImplemented`), `ActiveOrganizationContext` (**completo**) | `Data/Organizations/` |
| 228 | `ResponsiblePersonResolver` (`Normalize`, `Resolve`, `ResolveRoot`, `ApplyEdit`), `ResponsiblePersonInfo`, `ResponsiblePersonSource` | `Contracts/Hierarchy/ResponsiblePerson.cs` |
| 228 | Campos nuevos (parámetros opcionales al final): `SiteDto.OrganizationId/ResponsiblePerson`, `FloorDto.ResponsiblePerson`, `RoomDto.ResponsiblePerson/EffectiveResponsiblePerson/IsResponsibleInherited`, `RackDeviceDto.(idem)`, `FloorRowDto/RoomRowDto/DeviceRowDto.ResponsiblePerson(+Effective)`, `SiteDraft.ResponsiblePerson/OrganizationId`, `FloorDraft/RoomDraft.ResponsiblePerson`, `Create/UpdateDeviceCommand.ResponsiblePerson` | `Contracts/Dtos/*`, `Contracts/Commands/*` |
| 225 | `InvitationStatus`, `UserInvitationDto`, `CreateInvitationRequest`, `AcceptInvitationRequest`, `AcceptInvitationResult`, `InvitationErrorCode`, `InvitationRules` (7 días, `StatusOf`, `GenerateToken`, `NormalizeEmail`), `InvitationLinks` (`Build`, `TryParseToken` de `rackpulse://invite?token=`), `IUserInvitationService` | `Contracts/Users/InvitationContracts.cs` |
| 225 | `SqliteUserInvitationService` (lectura/mapeo reales; comandos = `NotImplemented`; acepta `TimeProvider`) | `Data/Users/` |
| 223 | `IHierarchyMoveService` (`MoveRoomToFloorAsync`, `MoveFloorToSiteAsync`, `MoveSiteToOrganizationAsync`), `HierarchyMoveOptions`, `PlanElementPolicy`, `HierarchyMoveKind`, `HierarchyMoveResultDto`, `HierarchyMoveErrorCode` | `Contracts/Hierarchy/HierarchyMoveContracts.cs` |
| 223 | `SqliteHierarchyMoveService` (stub `NotImplemented`) | `Data/Hierarchy/` |
| 224 | `NamingCategory`, `NamingSchemeRuleDto`, `NamingSchemeConfigDto`, `GenerateDeviceNameRequest`, `NamingContext`, `NamingSchemeDefaults` (mismos prefijos que `SqliteRackLayoutEditService.CodePrefix`), `INamingSchemeService` | `Contracts/Naming/NamingSchemeContracts.cs` |
| 224 | `DeviceNameFormatter` (`Format`, `NextAvailable`, `Validate`, `RackCode`) — reproduce `{prefijo}-{rack sin "RACK-"}-{n:00}` | `Core/Naming/DeviceNameFormatter.cs` |
| 224 | `SqliteNamingSchemeService` (config resuelta y `GenerateNameAsync` **reales**; `SaveRule/Reset` = `NotImplemented`) | `Data/Naming/` |
| 227 | `ResourceRowAction`, `ResourceRowActions` (acciones por pestaña + permiso), `ResourceExportFormat`, `ResourceFilterDto`, `ResourceExportRequest`, `ResourceExportResult`, `IResourceExportService` | `Contracts/Resources/ResourceActionContracts.cs` |
| 227 | `SqliteResourceExportService` (stub con fallo legible) | `Data/Export/SqliteResourceExportService.cs` |
| 226 | `CommandPaletteSection`, `CommandPaletteActionDto`, `CommandPaletteParsedQuery`, `CommandPaletteQuery` (`>`, `Parse`, `Score`, `Filter`), `ICommandPaletteActionProvider`, `ICommandPaletteService` | `Contracts/CommandPalette/CommandPaletteContracts.cs` |
| 222 | `SupportedLanguages` (`es-ES`/`en-US`, `Normalize`, `CultureOf`), `ILocalizationService`, `LanguageChangedEventArgs`, `IUserLanguagePreferenceService`, `IReportTextProvider`; `UserDto.PreferredLanguage`, `PdfReportRequest.Culture`, `CsvExportOptions.Culture` | `Contracts/Localization/LocalizationContracts.cs` |
| 222 | `SqliteUserLanguagePreferenceService` (**completo**) | `Data/Localization/` |

Todo registrado en `AddSqliteData()` (`Data/DependencyInjection/ServiceCollectionExtensions.cs`, bloque «P3 (Ola P3-0)»).
`ICommandPaletteService` e `ILocalizationService` se implementan y registran en la App (P3-C). `RackPulse.Mock` no
cambia (la App usa solo `AddSqliteData`); los mocks de los contratos nuevos son opcionales.

**Semántica clave de los drafts:** `ResponsiblePerson` nulo = conservar; vacío = borrar (heredar). Herencia: sala y
equipo heredan de **su planta** (equipo vía `Rack.FloorId`); sitio y planta no heredan; planta vacía → sin responsable.

## 3. Mapa de archivos por ola

Rutas relativas a `src/` salvo indicación. «Integración» = un único worker al final de la ola.

### Ola P3-A (3 workers en paralelo)

- **ORC-229 Multi-organización** — `RackPulse.Data/Organizations/SqliteOrganizationService.cs` (CRUD con
  `PermissionGate(ManageUsers)` + `ActivityRecorder`), `RackPulse.Data/Organizations/ActiveOrganizationContext.cs`,
  nuevo `RackPulse.Data/Organizations/OrganizationScope.cs` (extensiones `IQueryable` por organización activa: sitios,
  plantas, salas, racks, proyectos); nuevos `RackPulse.App/Views/Organizations/OrganizationsPage.xaml(.cs)`,
  `RackPulse.App/ViewModels/Organizations/OrganizationsViewModel.cs`, `RackPulse.App/Dialogs/OrganizationEditDialog.xaml(.cs)`,
  `RackPulse.App/Controls/Shell/OrganizationSwitcher.xaml(.cs)`; `tests/RackPulse.Tests/P3OrganizationTests.cs`.
- **ORC-228 Persona responsable** — `RackPulse.Data/Services/SqliteSiteQueryService.cs`, `SqliteRackQueryService.cs`
  (`ToDeviceDto`), `SqliteResourceQueryService.cs`, `SqliteRackLayoutEditService.cs` (solo el `RackDeviceDto`),
  `RackPulse.Data/Commands/SqliteWorkspaceCommandService.cs` (`SaveSiteAsync/SaveFloorAsync/SaveRoomAsync` con
  `ResponsiblePersonResolver.ApplyEdit`), `RackPulse.Data/Commands/SqliteInfrastructureCommandService.cs`
  (`Create/UpdateDeviceAsync`, solo `ResponsiblePerson`); UI `RackPulse.App/Dialogs/SiteEditDialog.xaml(.cs)`,
  `FloorEditDialog.xaml(.cs)`, `RoomEditDialog.xaml(.cs)`, `DeviceEditDialog.xaml(.cs)`,
  `RackPulse.App/Views/Parts/DeviceInfoPanel.xaml(.cs)`, `RackPulse.App/Services/SiteStructurePresenter.cs`;
  opcional `RackPulse.Data/Export/InfrastructureExportMapper.cs`; mocks `RackPulse.Mock/MockSiteService.cs`,
  `MockResourceQueryService.cs`; `tests/RackPulse.Tests/P3ResponsiblePersonTests.cs`.
- **ORC-225 Invitaciones** — `RackPulse.Data/Users/SqliteUserInvitationService.cs`; UI
  `RackPulse.App/Views/Users/UsersPage.xaml(.cs)`, `RackPulse.App/ViewModels/Users/UsersViewModel.cs`,
  `RackPulse.App/Controls/Users/AddUserDialog.xaml(.cs)` (modo invitar), nuevos
  `RackPulse.App/Controls/Users/InvitationsPanel.xaml(.cs)` y `RackPulse.App/Dialogs/AcceptInvitationDialog.xaml(.cs)`;
  `tests/RackPulse.Tests/P3InvitationTests.cs`.
- **Compartidos → P3-A Integración:** `RackPulse.App/App.xaml.cs` (DI de VMs nuevos + enlace `invite` en arranque),
  `RackPulse.App/Services/DeepLinkRouter.cs` y `ProtocolRegistration.cs` (host `invite` con
  `InvitationLinks.TryParseToken` antes de `RackPulseUriParser`), `RackPulse.App/ViewModels/ShellViewModel.cs`
  (hoy `OrganizationName`/`UserName` fijos «Acme Industrial S.L.»/«Laura Gómez» → `IActiveOrganizationContext` +
  `ICurrentUserService`), `RackPulse.App/Views/ShellPage.xaml(.cs)` (colocar `OrganizationSwitcher`),
  `RackPulse.App/Services/NavigationService.cs`/`INavigationService.cs` (clave de `OrganizationsPage`),
  `RackPulse.App/Themes/Icons.xaml`/`UniFiTheme.xaml`, `RackPulse.Data/DependencyInjection/ServiceCollectionExtensions.cs`
  (solo si aparece un servicio nuevo), `RackPulse.Mock/ServiceCollectionExtensions.cs`, y **la aplicación del filtro
  `OrganizationScope`** en `SqliteSiteQueryService.cs`, `SqliteResourceQueryService.cs`, `SqliteGlobalSearchService.cs`,
  `SqliteCsvExportService.cs`, `Reports/PdfReportDataLoader.cs`, `SqliteProjectService.cs`, más
  `SqliteWorkspaceCommandService` (inyectar `IActiveOrganizationContext` y fijar `OrganizationId` en `CreateSiteAsync`)
  — archivos que en P3-A toca ORC-228, por eso se cosen al final.

### Ola P3-B (3 workers en paralelo)

- **ORC-223 Mover a otro padre** — `RackPulse.Data/Hierarchy/SqliteHierarchyMoveService.cs` (reutiliza
  `Data/Services/RoomAssignment.cs` sin modificarlo); nuevos `RackPulse.App/Dialogs/MoveToParentDialog.xaml(.cs)` y
  `RackPulse.App/Services/HierarchyMovePresenter.cs`; puntos de entrada `RackPulse.App/Services/SiteStructurePresenter.cs`,
  `RackPulse.App/Views/Sites/SitesMapPage.xaml(.cs)`, `RackPulse.App/ViewModels/Sites/SitesMapViewModel.cs`;
  `tests/RackPulse.Tests/P3HierarchyMoveTests.cs`.
- **ORC-224 Paleta + esquema de nombres** — `RackPulse.Data/Naming/SqliteNamingSchemeService.cs`; sustituir la
  generación `CodePrefix` por `INamingSchemeService`/`DeviceNameFormatter` en
  `RackPulse.Data/Services/SqliteRackLayoutEditService.cs` y `RackPulse.Data/Commands/SqliteInfrastructureCommandService.cs`
  (0 regresiones: `NameFormatter_DefaultRules_MatchLegacyPrefixes`), `RackPulse.Data/Services/SqliteResourceQueryService.cs`
  solo si cambia el «Code»; UI `RackPulse.App/Views/Sites/FloorPlanEditorPage.xaml(.cs)`,
  `RackPulse.App/ViewModels/Sites/FloorPlanEditorViewModel.cs`, nuevo `RackPulse.App/Controls/FloorPlan/DevicePalette.xaml(.cs)`,
  nuevos `RackPulse.App/Controls/Settings/NamingSchemeSettingsPanel.xaml(.cs)` +
  `RackPulse.App/ViewModels/Settings/NamingSchemeSettingsViewModel.cs`; `tests/RackPulse.Tests/P3NamingSchemeTests.cs`.
- **ORC-227 Recursos** — `RackPulse.Data/Export/SqliteResourceExportService.cs`; UI
  `RackPulse.App/Views/Resources/ResourcesPage.xaml(.cs)`, `RackPulse.App/ViewModels/Resources/ResourcesViewModel.cs`,
  `RackPulse.App/Controls/Resources/ResourceTable.cs`, nuevo `RackPulse.App/Services/ResourceExportUiHelper.cs`
  (reutiliza `CsvExportUiHelper`/`PdfExportUiHelper` sin modificarlos); `tests/RackPulse.Tests/P3ResourceExportTests.cs`.
- **Compartidos → P3-B Integración:** `RackPulse.App/Views/Settings/SettingsPage.xaml(.cs)` y
  `RackPulse.App/ViewModels/Settings/SettingsViewModel.cs` (alojar `NamingSchemeSettingsPanel`), cableado de
  `ResourceRowAction.Move` de `ResourcesPage` al `HierarchyMovePresenter` de ORC-223, `RackPulse.App/App.xaml.cs` (DI),
  `Themes/Icons.xaml`, `Data/DependencyInjection/ServiceCollectionExtensions.cs` y `Mock/ServiceCollectionExtensions.cs`
  si hiciera falta.
- Ojo: ORC-224 y ORC-228 tocan `SqliteInfrastructureCommandService.cs`/`SqliteRackLayoutEditService.cs` pero en olas
  distintas (P3-B rebasa sobre P3-A).

### Ola P3-C (secuencial: ORC-226 → ORC-222)

- **ORC-226 Ctrl+K ejecutable** (primero) — `RackPulse.App/MainWindow.xaml(.cs)` (el cuadro Ctrl+K vive en la barra de
  título), `RackPulse.App/ViewModels/Search/GlobalSearchSuggestions.cs`, `RackPulse.App/Controls/Search/GlobalSearchTemplateSelector.cs`,
  nuevos `RackPulse.App/Services/CommandPalette/CommandPaletteService.cs` + proveedores (`NavigationActionProvider`,
  `AppearanceActionProvider`, `OrganizationActionProvider`, `CreateActionProvider`, `ExportActionProvider`,
  `SessionActionProvider`), `RackPulse.App/App.xaml.cs` (DI); `tests/RackPulse.Tests/P3CommandPaletteTests.cs`.
- **ORC-222 i18n** (después; toca casi todo el XAML) — nuevos `RackPulse.App/Strings/es-ES/Resources.resw`,
  `RackPulse.App/Strings/en-US/Resources.resw`, `RackPulse.App/Services/LocalizationService.cs`,
  `RackPulse.Data/Localization/ReportTextProvider.cs`; `x:Uid` en `RackPulse.App/Views/**`, `Dialogs/**`, `Controls/**`,
  `MainWindow.xaml`, `Views/ShellPage.xaml`; selector de idioma en `Views/Settings/SettingsPage.xaml(.cs)` /
  `ViewModels/Settings/SettingsViewModel.cs`; cultura en `Data/Reports/PdfReportDocumentComposer.cs`,
  `PdfReportService.cs`, `Data/Export/SqliteCsvExportService.cs`, `SqliteResourceExportService.cs`;
  `RackPulse.App/RackPulse.App.csproj` si hace falta `PRIResource`. No se puede paralelizar con ORC-226 (comparten
  `MainWindow.xaml`, `ShellPage.xaml`, `GlobalSearchSuggestions.cs` y textos de acciones).

## 4. Convenciones a copiar en los specs de P3-A/B/C

- **Iconos** (`src/RackPulse.App/Themes/Icons.xaml`): todo `PathIcon` < 20 px dentro de
  `<Viewbox Width="N" Height="N"><PathIcon Data="{StaticResource RpIcon…}"/></Viewbox>`, sin Width/Height en el PathIcon.
- **Diálogos** con scroll: `ScrollViewer Style="{StaticResource RpDialogScrollViewerStyle}"` (`Padding="0,0,16,0"`,
  `Themes/UniFiTheme.xaml`).
- **Permisos**: comandos con `PermissionGate` (`Data/Commands/PermissionGate.cs`; `CheckAsync`/`ThrowIfDeniedAsync`
  con `ResourceScopeTarget.Of(id)`), UI con `PageGate` (`App/Services/PageGate.cs`) y `PermissionUiHelper`.
- **Actividad**: `ActivityRecorder` (`Data/Services/ActivityRecorder.cs`) en cada escritura.
- **Errores**: comandos nunca lanzan por negocio → `CommandResult`/`CommandResult<T>` con `CommandErrorCode`;
  `CommandErrorCode.NotImplemented` solo en los stubs de P3-0 (ningún stub debe quedar al cerrar P3).
- **Planos/editores**: `InfiniteCanvasHost` (`App/Controls/Canvas/InfiniteCanvasHost.cs`); `RackDetailPage` en 3
  columnas; sala reservada `DEFAULT` (`RoomEntity.IsDefault`, `RoomEditDialog.ReservedDefaultName`) nunca editable/movible.
- **IDs fuertes** (`RoomId`, `OrganizationId`…) en contratos, no `Guid` crudo.
- **Esquema**: P3 no admite más migraciones; si un worker necesita columna nueva, escala al coordinador.
- **AutoVerify** (`App/Diagnostics/AutoVerifyRunner.cs`): solo con `RACKPULSE_PERF=1` + `RACKPULSE_AUTO_VERIFY=1`;
  en ese modo no se registra el protocolo ni se navega por enlaces (mantenerlo al tocar `App.xaml.cs`).
- Build: `dotnet build RackPulse.sln -c Debug -p:Platform=x64`; tests: `DOTNET_ROLL_FORWARD=Major dotnet test -c Release`.
