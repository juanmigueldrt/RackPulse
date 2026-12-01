# ADR-001: Arquitectura UI-First de tres proyectos

- **Estado:** Aceptado; superado en parte desde la Fase 2. Hoy hay cinco proyectos y la app registra solo `AddSqliteData()`. Siguen vigentes los principios (contratos asíncronos e inmutables, un único punto de composición, app sin empaquetar). El estado actual está en [docs/architecture.md](../architecture.md).
- **Fecha:** 2026-11-28
- **Issue:** ORC-154

## Contexto

RackPulse se construye en dos fases. En la Fase 1 se entrega toda la interfaz contra datos simulados. En la Fase 2 se sustituyen esos datos por un motor de grafo y SQLite. El cambio de fase no debe obligar a reescribir XAML ni ViewModels.

Además, varios sub-agentes trabajan en paralelo sobre el mismo repositorio, así que la estructura debe evitar que dos de ellos editen el mismo archivo.

## Decisión

### 1. Tres proyectos

```
RackPulse.App  ──►  RackPulse.Contracts  ◄──  RackPulse.Mock
      │                                            ▲
      └────────────────────────────────────────────┘
               (solo desde App.xaml.cs)
```

| Proyecto | Destino | Contenido | Dependencias |
|---|---|---|---|
| `RackPulse.Contracts` | `net8.0` | Interfaces, DTOs `record`, identificadores y enumeraciones | Ninguna |
| `RackPulse.Mock` | `net8.0` | `MockNetworkDataService` y `AddMockData()` | `Contracts`, `DI.Abstractions` |
| `RackPulse.App` | `net8.0-windows10.0.19041.0` | WinUI 3, ViewModels, controles, temas | `Contracts`, `Mock` |

En la Fase 2 se añade `RackPulse.Data` (EF Core + SQLite) al mismo nivel que `Mock`.

### 2. La UI solo conoce dos interfaces

- `IRackQueryService`: racks, equipos, puertos, rosetas y equipos finales.
- `IPortTraceTooltipService`: cadena física de un puerto.

`IMockNetworkDataService` hereda de ambas y solo se nombra dentro de `RackPulse.Mock`. Ninguna vista ni ViewModel la referencia.

### 3. Un único punto de cambio

`App.ConfigureServices()` en `src/RackPulse.App/App.xaml.cs` es el único lugar que elige la fuente de datos:

```csharp
services.AddMockData();      // Fase 1
// services.AddSqliteData(); // Fase 2
```

Fuera de ese método, `RackPulse.App` no usa ningún tipo de `RackPulse.Mock`.

### 4. Contratos asíncronos e inmutables

- Todas las operaciones devuelven `Task` o `ValueTask`, aunque el mock responda al instante. Así SQLite no cambia ninguna firma.
- Los DTOs son `record` inmutables.
- Una cadena incompleta se expresa como dato (`TraceCompleteness` y `WarningMessage`). La vista no deduce nada: solo pinta lo que recibe.

### 5. App sin empaquetar

`RackPulse.App` se compila sin MSIX (`WindowsPackageType=None`) y con el runtime de Windows App SDK incluido (`WindowsAppSDKSelfContained=true`).

También lleva su propio runtime de .NET 8 (`SelfContained=true`), porque la máquina de desarrollo solo tiene instalado el runtime de .NET 10 y sin esto el `.exe` no arranca.

Motivo: `dotnet build` produce un `.exe` que arranca directamente, sin registrar un paquete ni instalar certificados. Eso simplifica la verificación por parte de los agentes. El empaquetado para distribución se decide más adelante y no afecta al código.

### 6. Versiones

- SDK instalado: .NET 10.0.404. Compila los destinos `net8.0` sin problema.
- C# 12 (`LangVersion` fijado en los tres proyectos).
- `Microsoft.WindowsAppSDK` 2.7.0, `CommunityToolkit.Mvvm` 8.4.0, `Microsoft.Extensions.DependencyInjection` 8.0.1.
- Plataformas de la app: `x64` y `ARM64`. La solución compila `x64` por defecto.

### 7. Estructura de `RackPulse.App`

```
src/RackPulse.App/
├── App.xaml(.cs)          Recursos fusionados y composición de servicios
├── MainWindow.xaml(.cs)   Ventana; aloja el shell
├── Themes/                UniFiTheme.xaml, Icons.xaml
├── Views/                 Páginas
├── ViewModels/            ViewModels (CommunityToolkit.Mvvm)
├── Controls/              Controles propios: Rack, Chassis, Ports, Tooltip
└── Services/              Servicios de UI (navegación)
```

Espacio de nombres raíz: `RackPulse.App`. Los archivos nuevos se incluyen solos en la compilación: no hace falta tocar el `.csproj`.

### 8. Propiedad de archivos para el trabajo en paralelo

- Cada issue declara sus archivos propios. Un agente no edita archivos de otro issue.
- `RackPulse.sln` y los `.csproj` quedan cerrados tras el scaffold (ORC-155). Si un issue necesita un paquete nuevo, lo pide al orquestador.
- `App.xaml` ya fusiona `Themes/UniFiTheme.xaml` y `Themes/Icons.xaml`. Los issues de tema e iconos rellenan esos archivos sin tocar `App.xaml`.
- `App.xaml.cs` y `MainWindow.xaml` pertenecen al issue del shell (ORC-160). Después, cada issue añade como mucho una línea de registro en `ConfigureServices()`.
- Los contratos solo los cambia el orquestador.

## Consecuencias

**A favor**

- El paso a SQLite se limita a un proyecto nuevo y una línea de DI.
- La interfaz se puede validar con el usuario antes de invertir en persistencia.
- Tres o cuatro agentes pueden trabajar a la vez sin conflictos de fusión.

**En contra**

- Los contratos se diseñan antes de conocer el esquema real. Puede hacer falta ampliarlos en la Fase 2. Se acepta: ampliar un `record` no rompe el XAML.
- Precalcular las trazas de un rack entero al abrirlo (ver ADR-002) exige que la implementación real también lo haga con rapidez.

## Prohibido en la Fase 1

SQLite, EF Core, migraciones, repositorios y cualquier lógica de persistencia.
