# RackPulse

Instrucciones para agentes de IA que trabajan en este repositorio. Mantén este archivo corto: aquí van comandos, límites y el mapa hacia las fuentes detalladas.

## Producto y stack

- **Un solo usuario:** la app es de un solo usuario, instalable en varias máquinas. Los roles internos no son una frontera de seguridad.
- **Qué es:** app de escritorio Windows para documentar infraestructura de red (racks, patch panels, rosetas, equipos, locales y planos) con trazabilidad física multi-salto. Detalle en [PRODUCT.md](PRODUCT.md).
- **Stack:** C# 12, .NET 8, WinUI 3 (Windows App SDK), EF Core 8 + SQLite local, xUnit. Sin servicios propios en la nube ni cadena de herramientas de JavaScript; el único JavaScript es el anfitrión del mapa (`src/RackPulse.App/Assets/Map/`), que corre en WebView2.
- **Proyectos:** `src/RackPulse.{App,Contracts,Core,Data,Mock}` y `tests/RackPulse.Tests`. Mapa y límites en [docs/architecture.md](docs/architecture.md).

## Comandos canónicos

Shell: PowerShell 7 en Windows. Ejecuta desde la raíz del repositorio.

| Acción | Comando |
|---|---|
| Verificación completa (build + tests) | `pwsh scripts/verify.ps1` |
| Solo compilar | `pwsh scripts/verify.ps1 -SkipTests` |
| Subconjunto de tests | `pwsh scripts/verify.ps1 -Filter "FullyQualifiedName~Traceability"` |
| Restaurar | `dotnet restore RackPulse.sln` |
| Arrancar la app | `src\RackPulse.App\bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\RackPulse.App.exe` |
| Paquetes vulnerables | `dotnet list RackPulse.sln package --vulnerable --include-transitive` |
| Actualizar el grafo de código | `graphify update .` |

- `dotnet test` directo falla en máquinas sin runtime de .NET 8. Usa el script, que activa `DOTNET_ROLL_FORWARD=Major` cuando hace falta.
- El compilador es el control de tipos y de análisis. No hay un linter aparte. No añadas avisos nuevos: la app tiene 86 heredados, que solo aparecen al recompilarla entera (ver `docs/quality.md`).
- Primera ejecución, base de datos y problemas conocidos: [docs/onboarding.md](docs/onboarding.md).

## Límites que no se cruzan sin una decisión explícita

- No cambies el stack, el TFM ni versiones mayores de paquetes.
- No edites migraciones de EF Core ya confirmadas en git. Los cambios de esquema van en una migración nueva.
- No abras, migres ni borres la base real del usuario (`%LocalAppData%\RackPulse\`). Los tests usan SQLite en memoria o archivos temporales.
- No publiques, no hagas push ni añadas hooks de git, protecciones de rama o CI sin que se pida.
- No debilites tests, validaciones ni permisos para que una comprobación pase.
- Ningún color fuera de los diccionarios de tema de `src/RackPulse.App/Themes/`. Los tokens de color del Design System Fluent 2 van en `Themes/Colors.xaml` (claves `Ds*` y `Rp*`); `Themes/UniFiTheme.xaml` ya fue sustituido en `App.xaml` (ORC-247, Opción C) por `Colors`, `Typography`, `Metrics` y `Controls`; las vistas se migran en ORC-249. No sobrescribas `SystemAccentColor*` ni `AccentButton*`: el acento es el del sistema Windows. Excepciones conocidas y decisiones del diseño en [docs/design.md](docs/design.md).
- Los textos de interfaz nuevos van en `Strings/` (es-ES y en-US), no escritos en el XAML ni en el código. Hay texto antiguo sin localizar (por ejemplo Facturación e Invitaciones): no lo tomes como modelo.
- Nada de secretos, rutas personales ni datos reales en código, documentos o tests.

## Acuerdos de trabajo

- Lee las instrucciones y el código afectado antes de editar. Distingue lo observado, lo supuesto, lo decidido y la evidencia.
- Define el criterio de aceptación y el comando que lo comprueba antes de implementar. Un arreglo necesita reproducción y test de regresión cuando sea viable.
- Haz el cambio completo más pequeño. No añadas abstracciones ni configuración para casos que no existen.
- Ejecuta `pwsh scripts/verify.ps1` antes de dar algo por terminado. Informa de lo que se ejecutó de verdad; si algo no se pudo comprobar, dilo.
- Un bloqueo parcial solo detiene lo que depende de él. Sigue con el resto.
- Actualiza el documento responsable en el mismo cambio que altera comportamiento, comandos, esquema, límites o configuración.
- Trabajo sin terminar que pasa a otra sesión: usa [docs/templates/task-handoff.md](docs/templates/task-handoff.md). Al retomar, comprueba el estado real antes de fiarte del traspaso.

## Herramientas

| Herramienta | Uso |
|---|---|
| Context7 | Documentación actual de WinUI, Windows App SDK, EF Core, xUnit. Una consulta por concepto, con la versión real. Sin código privado ni secretos. |
| Graphify | `graphify query "<pregunta>"`, `graphify explain "<símbolo>"`, `graphify affected "<símbolo>"`. El grafo está en `graphify-out/` (no versionado). Regenera tras cambios grandes. |
| RTK | Un hook reescribe los comandos del shell Bash (`git`, `dotnet`, `grep`, `ls` y otros) y resume o recorta su salida. Si ves «hidden» o «+N more», falta contenido: usa `rtk proxy <comando>` para la salida completa, o las herramientas de lectura y búsqueda del cliente. No afecta a PowerShell. |
| Superpowers | Proceso proporcional: diseño antes de implementar en cambios no triviales, depuración sistemática, verificación antes de cerrar. |
| Ponytail | El cambio completo más pequeño. |
| Caveman | Conversación concisa. El código, los documentos y los commits se escriben con redacción normal. |
| Revisión de seguridad | [docs/prompts/security-review.md](docs/prompts/security-review.md). Solo lectura, informe privado fuera del repositorio. |

Estado, versiones y evidencia de cada integración: [docs/setup.md](docs/setup.md).

## Delegación y revisión

- Delega cuando el contexto merece aislarse o hay trabajo independiente. Para una búsqueda o un cambio pequeño, hazlo directamente.
- Cada tarea delegada lleva objetivo, contexto mínimo, archivos permitidos, criterios de aceptación, comprobaciones y formato de respuesta.
- Un solo escritor por archivo. Los `.csproj`, `RackPulse.sln`, las migraciones y las operaciones de git son del coordinador.
- No ejecutes dos compilaciones a la vez sobre el mismo árbol: comparten `bin/` y `obj/`.
- Elige el modelo más ligero que cumpla el criterio con confianza. Arquitectura, seguridad, permisos, migraciones y datos usan más capacidad desde el principio.
- El coordinador revisa el diff y vuelve a ejecutar las comprobaciones aunque el trabajador informe de éxito.
- Revisión independiente para cambios no triviales, con alcance según el riesgo. Criterios en [docs/quality.md](docs/quality.md).

## Git

- Commits pequeños con el identificador del issue de Linear (`ORC-123`) cuando exista.
- Mensajes en redacción normal, en el idioma que ya usa el historial.

## Mapa de documentación

| Documento | Responde a |
|---|---|
| [README.md](README.md) | Qué es y cómo arrancarlo |
| [PRODUCT.md](PRODUCT.md) | Producto, flujos, capacidades y alcance |
| [docs/architecture.md](docs/architecture.md) | Stack, mapa de código, límites, datos y migraciones |
| [docs/design.md](docs/design.md) | Sistema visual, componentes, interacción |
| [docs/onboarding.md](docs/onboarding.md) | Requisitos, primera ejecución, base de datos |
| [docs/quality.md](docs/quality.md) | Comprobaciones, tests, revisión, seguridad, mediciones |
| [docs/setup.md](docs/setup.md) | Herramientas del harness, decisiones y evidencia |
| [docs/adr/](docs/adr/) | Decisiones de arquitectura |
| `docs/P2-0-foundation.md`, `docs/P3-0-foundation.md` | Base técnica y esquema de los bloques P2 y P3 |
| [.claude/memory/MEMORY.md](.claude/memory/MEMORY.md) | Lecciones recurrentes, bajo demanda |
