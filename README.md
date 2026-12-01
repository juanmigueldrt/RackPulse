# RackPulse

Aplicación de escritorio para Windows que documenta infraestructura de red: racks, patch panels, rosetas, equipos finales, locales y planos de planta. Al pasar el cursor por un puerto muestra la cadena física completa, desde el equipo en el rack hasta el dispositivo del usuario.

Construida con C# 12, .NET 8, WinUI 3 (Windows App SDK) y una base de datos SQLite local.

## Ejecutar

Requisitos: Windows 10 19041 o posterior (o Windows 11) y el SDK de .NET 8 o superior.

```powershell
dotnet restore RackPulse.sln
pwsh scripts/verify.ps1
src\RackPulse.App\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\RackPulse.App.exe
```

`scripts/verify.ps1` compila la solución y ejecuta los tests. Detalles de la primera ejecución, la base de datos y los problemas conocidos en [docs/onboarding.md](docs/onboarding.md).

## Documentación

| Documento | Contenido |
|---|---|
| [PRODUCT.md](PRODUCT.md) | Producto, flujos, capacidades y alcance |
| [docs/architecture.md](docs/architecture.md) | Stack, mapa de código, límites, datos y migraciones |
| [docs/design.md](docs/design.md) | Sistema visual, componentes e interacción |
| [docs/onboarding.md](docs/onboarding.md) | Requisitos, primera ejecución y base de datos |
| [docs/quality.md](docs/quality.md) | Comprobaciones, tests, revisión y seguridad |
| [docs/setup.md](docs/setup.md) | Herramientas de desarrollo asistido por IA y su estado |
| [AGENTS.md](AGENTS.md) | Instrucciones para agentes de IA |
| [docs/adr/](docs/adr/) | Decisiones de arquitectura |

## Estado

El trabajo se organiza por bloques en Linear (identificadores `ORC-…`). El historial de git y los documentos `docs/P2-0-foundation.md` y `docs/P3-0-foundation.md` recogen lo entregado en cada bloque.
