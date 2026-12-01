# Onboarding

Guía para compilar, arrancar y verificar RackPulse en una máquina nueva.
Arquitectura: [docs/architecture.md](architecture.md). Entorno de agentes: [docs/setup.md](setup.md).

## 1. Requisitos

- Windows 10 versión 19041 (2004) o superior, o Windows 11.
- Plataforma x64 o ARM64. La solución compila `x64` por defecto; la app admite `x64` y `ARM64`.
- .NET SDK capaz de compilar `net8.0`. Las librerías y los tests apuntan a `net8.0`; la app, a `net8.0-windows10.0.19041.0`.
- La app es autocontenida: lleva su propio runtime de .NET 8 y de Windows App SDK. No hace falta instalarlos para ejecutarla.
- Con solo el SDK/runtime de .NET 10 instalado, `dotnet build` funciona. `dotnet test` necesita `DOTNET_ROLL_FORWARD=Major`
  (comentario en `tests/RackPulse.Tests/RackPulse.Tests.csproj`). El SDK de .NET 10.0.404 es el que cita ADR-001.
- No se usa MSIX ni certificados.

## 2. Primera ejecución

Desde la raíz del repositorio, en PowerShell:

```powershell
dotnet restore RackPulse.sln
dotnet build RackPulse.sln -c Debug -p:Platform=x64
& ".\src\RackPulse.App\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\RackPulse.App.exe"
```

- El comando de compilación es el que cita P3-0. La compilación para ARM64 no está verificada: el proyecto de la app declara la plataforma, pero la solución solo define `Any CPU`, `x64` y `x86`.
- El primer arranque crea la base, aplica migraciones y siembra datos demo. Puede tardar más que los siguientes.
- Sesión por defecto: administrador local. Las contraseñas demo por rol están en el comentario de `src/RackPulse.Data/Security/LocalPasswordHasher.cs`.
- Verificación única de todo el proyecto: `pwsh scripts/verify.ps1`. Compila y ejecuta los tests; activa `DOTNET_ROLL_FORWARD=Major` por sí solo si falta el runtime de .NET 8.

## 3. Base de datos

- Archivo: `%LocalAppData%\RackPulse\rackpulse.db` (más `-wal` y `-shm` mientras está abierta). Con `RACKPULSE_PERF=1` se usa `rackpulse-perf.db` en la misma carpeta.
- Primer arranque: `App.xaml.cs` llama a `PrepareRackPulseDatabaseAsync`. Aplica migraciones, siembra la demo si la base está vacía y ejecuta ajustes de datos idempotentes (detalle en [architecture.md](architecture.md#4-datos-y-migraciones)).
- Hay 4 migraciones: `InitialCreate`, `P1SchemaUpdate`, `P3SchemaUpdate`, `UxSiteCategory`.

### Empezar de cero con seguridad

> Solo para el responsable del proyecto, a mano. Un agente de IA nunca abre, migra ni borra la base real (ver `AGENTS.md`).

Cierra la app y haz copia antes de borrar:

```powershell
$dir = Join-Path $env:LOCALAPPDATA 'RackPulse'
$backup = Join-Path $env:TEMP ("rackpulse-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
Copy-Item $dir $backup -Recurse
Remove-Item (Join-Path $dir 'rackpulse.db*')
```

El siguiente arranque recrea y siembra la base. Para restaurar, copia de vuelta los archivos `rackpulse.db*` de la copia.

### Crear una migración nueva

El proyecto está preparado: `RackPulse.Data` referencia `Microsoft.EntityFrameworkCore.Design` 8.0.34 y existe una fábrica de tiempo de diseño
(`src/RackPulse.Data/Persistence/RackPulseDbContextFactory.cs`). La fábrica lee `RACKPULSE_DB_PATH` si está definida.

```powershell
$env:RACKPULSE_DB_PATH = Join-Path $env:TEMP 'rackpulse-design.db'
dotnet ef migrations add NombreMigracion --project src\RackPulse.Data --startup-project src\RackPulse.Data
```

- No se pudo confirmar que la herramienta `dotnet-ef` esté instalada: no hay manifiesto `.config/dotnet-tools.json` en el repositorio. Instálala con `dotnet tool install --global dotnet-ef --version 8.0.34` (suposición: versión alineada con EF Core 8.0.34).
- El comando exacto no se ha ejecutado en este trabajo; verifícalo antes de fiarte de él.
- No edites migraciones ya publicadas (`InitialCreate`, `P1SchemaUpdate`, `P3SchemaUpdate`, `UxSiteCategory`). Crea una nueva.
- Tras crearla, ejecuta los tests: uno compara el modelo con el snapshot y los de migraciones cuentan migraciones y tablas (`SqliteMigrationsAndRepositoriesTests`, `P1FoundationTests`). Es posible que haya que ajustar esos recuentos, como se hizo en P3-0.

## 4. Verificar

```powershell
dotnet build RackPulse.sln -c Debug -p:Platform=x64
$env:DOTNET_ROLL_FORWARD = 'Major'   # solo si no tienes el runtime de .NET 8
dotnet test tests\RackPulse.Tests\RackPulse.Tests.csproj -c Release
```

P3-0 cita `DOTNET_ROLL_FORWARD=Major dotnet test -c Release`. Los tests usan SQLite `:memory:` o archivos temporales, no tu base real.

### Autoverificación y diagnóstico de la app

No hay argumentos de línea de comandos para esto: se activan con variables de entorno antes de arrancar.

| Variable | Efecto |
|---|---|
| `RACKPULSE_PERF=1` | Activa `PerfProbe` y usa la base `rackpulse-perf.db`. |
| `RACKPULSE_AUTO_VERIFY=1` | Con `RACKPULSE_PERF=1`, ejecuta `AutoVerifyRunner`: mide, recorre vistas, captura PNG, escribe CSV/JSON y cierra la app. |
| `RACKPULSE_CAPTURE_DIR`, `RACKPULSE_REPORT_DIR` | Carpetas de capturas y de informes. |
| `RACKPULSE_WARM_OPENS`, `RACKPULSE_WINDOW_SIZE` (`1280x800`), `RACKPULSE_SKIP_TOUR`, `RACKPULSE_SWEEP_LIMIT` | Ajustes del recorrido. |
| `RACKPULSE_DB_PATH` | Solo para `dotnet ef` (design-time). La app no la lee. |

Ejemplo (suposición: las rutas de salida son tuyas; `AutoVerifyRunner` crea lo que necesite):

```powershell
$env:RACKPULSE_PERF = '1'; $env:RACKPULSE_AUTO_VERIFY = '1'
$env:RACKPULSE_CAPTURE_DIR = Join-Path $env:TEMP 'rp-capturas'
& ".\src\RackPulse.App\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\RackPulse.App.exe"
```

Procedimiento y resultados de referencia: [docs/perf/M2-11-medicion.md](perf/M2-11-medicion.md).
Limpia las variables al terminar (`Remove-Item Env:RACKPULSE_PERF`, etc.): afectan a todo lo que lances desde esa consola.

## 5. Agentes

Reglas y flujo para agentes de IA: [AGENTS.md](../AGENTS.md). Preparación del entorno: [docs/setup.md](setup.md).

## 6. Problemas conocidos

- **Solo runtime de .NET 10**: `dotnet test` falla al buscar el runtime 8 sin `DOTNET_ROLL_FORWARD=Major`. La app no lo necesita (autocontenida).
- **Archivo de base bloqueado**: si la app está abierta, `rackpulse.db` y sus `-wal`/`-shm` están en uso. Ciérrala antes de copiar o borrar.
- **Datos demo y cambios de esquema**: una base antigua se migra en el arranque. Haz copia antes si contiene datos que importen.
- **Rutas largas**: las rutas de salida de WinUI son largas (`bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\`). Si el repositorio está muy anidado, la compilación puede fallar por el límite de 260 caracteres (suposición: no documentado en el repositorio).
- **Geocodificación y mapas**: requieren red (Nominatim/OSM; mosaicos según la plantilla configurada). Sin red, esas funciones no responden.
- **Medición de rendimiento**: los tiempos de M2-11 dependen del hardware descrito en su propio documento. No los compares con otra máquina sin repetirlos.
- **Galería de tooltips** (`Views/Dev/`): página de desarrollo con casos del mock; AutoVerify la visita.
