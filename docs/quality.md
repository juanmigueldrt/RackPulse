# Calidad

Cómo se comprueba RackPulse, qué se mide y cómo se revisa. Última actualización: 2026-12-02.

## Comandos

| Comprobación | Comando | Qué garantiza |
|---|---|---|
| Verificación completa | `pwsh scripts/verify.ps1` | Compila la solución (0 errores) y ejecuta todos los tests |
| Solo compilación | `pwsh scripts/verify.ps1 -SkipTests` | 0 errores. No exige 0 avisos: hay avisos heredados |
| Contar avisos | `dotnet build src/RackPulse.App/RackPulse.App.csproj -p:Platform=x64 --no-incremental` | Recompila la app entera; una compilación incremental no los muestra |
| Subconjunto de tests | `pwsh scripts/verify.ps1 -Filter "<filtro>"` | Mismo filtro que `dotnet test --filter`; falla si el filtro no selecciona ningún test |
| Paquetes vulnerables | `dotnet list RackPulse.sln package --vulnerable --include-transitive` | Consulta los avisos del origen NuGet configurado |
| Paquetes desactualizados | `dotnet list RackPulse.sln package --outdated` | Informativo; no implica actualizar |
| Formato (medición) | `dotnet format whitespace RackPulse.sln --verify-no-changes --no-restore` | Solo medición; no es un control obligatorio |

`scripts/verify.ps1` no publica, no toca la base real del usuario y no aplica migraciones sobre ella. No hay CI: la verificación es local.

## Reglas base

- La compilación es el control de tipos y de análisis. Los proyectos tienen `Nullable` activado.
- Los tests no dependen de la base real: usan SQLite en memoria o archivos temporales.
- Un arreglo lleva un test de regresión cuando es viable.
- No se desactivan tests ni se relajan validaciones o permisos para que algo pase.
- Reglas de arquitectura, datos y diseño: [architecture.md](architecture.md) y [design.md](design.md).

## Estrategia de tests

- **Unitarios e integración (xUnit):** `tests/RackPulse.Tests`. Cubren `Core`, `Data` (repositorios, migraciones, actualizaciones de datos) y `Mock`. El proyecto de tests no referencia `RackPulse.App`.
- **Interfaz:** no hay tests automáticos de interfaz en xUnit. La app incluye un modo de autoverificación (`src/RackPulse.App/Diagnostics/AutoVerifyRunner.cs`) y mediciones en `docs/perf/`. Cómo activarlo: [onboarding.md](onboarding.md).
- **Evidencias distintas:** compila, pasa tests, arranca, la pantalla se ve bien y la interacción funciona son comprobaciones diferentes. Al informar, di cuál se hizo.

## Línea base medida (2026-12-02, commit `bb30606`)

| Medida | Resultado |
|---|---|
| Compilación | 0 errores. 86 avisos heredados en `RackPulse.App` al recompilar entera: 84 `MVVMTK0045` y 2 `CS0618` |
| Tests | 1247 superados, 0 fallidos, 0 omitidos (unos 95 s). Tras los cambios del 2026-12-02: 1261 |
| Paquetes vulnerables | Ninguno según el origen NuGet, incluidos los transitivos |
| Paquetes desactualizados | 9 con versión más reciente; no se ha actualizado ninguno |
| Formato de espacios | `dotnet format whitespace` devuelve código 2: hay diferencias de formato sin corregir |
| Analizadores | Ningún proyecto define `TreatWarningsAsErrors`, `AnalysisLevel` ni `EnforceCodeStyleInBuild` |
| Archivos de más de 350 líneas | 106 de 532 (sin contar migraciones); 14 superan las 700 |

Antes del setup, `dotnet test` no arrancaba en esta máquina por la falta del runtime de .NET 8. `scripts/verify.ps1` lo resuelve.

### Avisos del compilador

Una primera medición dio «0 avisos» por error: salía de compilaciones incrementales, que no vuelven a compilar la app y por eso no repiten sus avisos. La medición correcta, con `--no-incremental` sobre el commit `bb30606`, es de 86 avisos en `RackPulse.App`:

- 84 `MVVMTK0045`: campos con `[ObservableProperty]` que el toolkit MVVM recomienda convertir en propiedades parciales para compatibilidad con AOT en WinUI.
- 2 `CS0618`: uso de una API marcada como obsoleta.

Plan: no añadir avisos nuevos; convertir los `[ObservableProperty]` por ViewModel cuando se toque cada uno; exigir 0 avisos (`-warnaserror`) solo cuando el recuento llegue a cero. Se probó `-warnaserror` en el script el 2026-12-02 y se retiró porque rompía la compilación con los avisos heredados.

### Tamaño de archivo

La referencia es 350 líneas por archivo. No es un control automático. Reparto de los 106 archivos que la superan: App 66, Tests 18, Data 15, Core 4, Contracts 2, Mock 1.

Los mayores: `Diagnostics/AutoVerifyRunner.cs` (1616), `Views/Sites/FloorPlanEditorPage.xaml` (1022), `Controls/Chassis/ChassisBase.cs` (1002), `ViewModels/Sites/FloorPlanEditorViewModel.cs` (948), `Data/Reports/PdfReportDataLoader.cs` (848), `Views/Resources/ResourcesPage.xaml.cs` (841).

Plan de reducción:

1. Los archivos nuevos nacen por debajo de 350 líneas.
2. Un archivo que ya supera la referencia no crece: quien lo toque extrae antes de añadir.
3. La reducción de los 14 archivos de más de 700 líneas es trabajo aparte, por responsabilidad real y con tests antes. No se hace como limpieza de paso.
4. Las migraciones de EF Core y sus `.Designer.cs` son generadas y quedan fuera.

### Mejoras propuestas, no adoptadas

Cada una requiere una decisión propia porque puede generar muchos avisos en código existente:

- Activar analizadores con `AnalysisLevel` y un `.editorconfig`. Empezar en nivel aviso, contar por regla y endurecer solo las reglas sin infracciones.
- Corregir el formato de espacios en un commit dedicado y después exigir `dotnet format --verify-no-changes`.
- Añadir un archivo de bloqueo de paquetes (`packages.lock.json`) para compilaciones reproducibles.
- `UniFiTheme.xaml` define la mayoría de los pinceles de sus `ThemeDictionaries` con `{ThemeResource}` y usa la clave `Default`. La guía oficial recomienda `{StaticResource}` dentro de los diccionarios de tema y claves explícitas `Light` y `Dark`. Esto solo afecta a las definiciones dentro del tema: las páginas y los estilos deben seguir usando `{ThemeResource}`. El cambio de tema funciona hoy; revisar si aparecen colores incorrectos al cambiar de tema.

## Revisión tras implementar o corregir

Se elige el alcance según el diff real. No hay un panel fijo ni un número obligatorio de rondas.

| Alcance | Cuándo |
|---|---|
| Requisitos y comportamiento | Siempre |
| Regresiones y tests | Siempre que cambie lógica |
| Seguridad y datos | Usuarios, permisos, importación, exportación, rutas de archivo, red, SQL |
| Integraciones y configuración | `.csproj`, DI, arranque, migraciones |
| Accesibilidad y experiencia | Cambios de interfaz |
| Rendimiento medido | Lienzo de rack, plano, hover, arranque |

- El revisor trabaja en solo lectura y devuelve hallazgos con gravedad, ubicación, escenario concreto de fallo y evidencia.
- El coordinador verifica y deduplica. Los arreglos vuelven al autor del cambio y se repiten las comprobaciones afectadas.
- Se termina cuando los hallazgos relevantes están resueltos o tienen una disposición explícita y las comprobaciones pasan.
- Herramientas disponibles: `/code-review` y `/security-review` de Claude Code.

## Revisión de seguridad

- **Procedimiento:** [prompts/security-review.md](prompts/security-review.md), copiado del Vibe Coding Toolkit (revisión `7ef68dd`). Solo lectura por defecto. Sirve para una línea base del repositorio o para un diff concreto (`base=` y `head=`).
- **Informe:** siempre fuera del repositorio, en `%LOCALAPPDATA%\security-reviews\`. Nunca se versiona.
- **Límites:** no instala nada, no corrige, no sondea servicios desplegados ni sube código. Que un área no tenga hallazgos no significa que sea segura.
- **Adaptación a este proyecto:** es una app de escritorio. El foco está en sesión y permisos dentro de la app, importación y exportación, rutas de archivo, red saliente (mapa y geocodificación), puntos de entrada de diagnóstico y el protocolo `rackpulse://`.
- **Última línea base:** 2026-12-01 (UTC), commit `bb30606`, análisis estático sin ejecución. Resultado: 2 hallazgos de gravedad alta, 3 de gravedad media y 7 de gravedad baja o de endurecimiento. Ninguno se ha corregido: los arreglos requieren una instrucción aparte. El detalle está en el informe privado.
- **Lectura con la decisión de un solo usuario (2026-12-02):** el informe advertía de que sus gravedades suponían varios usuarios compartiendo la instalación. Con un solo usuario, los cuatro hallazgos sobre sesión, contraseñas de demostración, importación de copias con usuarios y roles, e invitaciones pasan a informativos. Siguen vigentes los que no dependen de eso: ruta de imagen de plano tomada de un JSON importado (puede apuntar a un recurso de red), MapLibre cargado desde un CDN sin comprobación de integridad, plantilla de teselas que admite `http://`, base de datos sin cifrar, punto de entrada de diagnóstico activo en compilaciones de publicación y protocolo `rackpulse://`.
- **Cuándo repetirla:** antes de distribuir la app a terceros y tras cambios en usuarios, permisos, importación o red.

## Evaluación del harness

Comprueba que el agente usa bien las instrucciones, las herramientas y la evidencia. No sustituye a los tests de la app.

- **Procedimiento:** guía `docs/07-harness-evaluation.md` y prompt `docs/prompts/14-harness-evaluation.md` del Vibe Coding Toolkit, revisión `7ef68dd`. Los casos se ejecutan en copias desechables fuera del repositorio, con el evaluador fuera del alcance de escritura del agente.
- **Requisito:** Node.js, solo para el evaluador y el fixture del toolkit. La app no depende de Node.
- **Cuándo repetirla:** tras un cambio material en `AGENTS.md`, la memoria, las skills, la versión del cliente o el modelo.
- **Resultados:** en [setup.md](setup.md).

### Mejora medida del harness (adaptación inspirada en Harness2)

Modo adoptado: método nativo, sin instalar nada. Es una adaptación: no ejecuta el framework Harness2 ni reproduce sus resultados. Fuente: guía `docs/tools/23-harness2.md` y prompt `docs/prompts/15-harness-improvement.md` del toolkit, revisión `7ef68dd`.

Procedimiento, solo cuando hay un fallo observado del harness:

1. Describe un único fallo observado en instrucciones, memoria, contexto o uso de herramientas. Define la tarea, las entradas, el comportamiento esperado, las comprobaciones independientes y la condición de parada.
2. Captura la línea base en una copia desechable: cliente, modelo, permisos, comandos, revisión y resultados.
3. Propón un único cambio pequeño en los archivos del harness (`AGENTS.md`, `CLAUDE.md`, `.claude/memory/`, estos documentos) y pruébalo desde el mismo estado inicial.
4. No cambies el evaluador, los criterios de aceptación ni los permisos. No añadas dependencias, hooks ni orquestadores.
5. Adopta el cambio solo si la evidencia lo respalda. En caso contrario, conserva la línea base y anota el intento.
6. Presupuesto por defecto: una comparación de un candidato, y después informar.

Sin un fallo observado no se modifica nada. El registro de cada intento va en [setup.md](setup.md).

## Dependencias y entrega

- No se actualizan versiones mayores sin una decisión explícita.
- Antes de actualizar un paquete: registro de cambios, compatibilidad con `net8.0` y con Windows App SDK, y verificación completa.
- La app no se publica ni se empaqueta de forma automática. No hay automatización de despliegue.

## Mantenimiento

Actualiza este documento cuando cambien los comandos de verificación, la estrategia de tests, las reglas adoptadas o tras una nueva línea base de seguridad o del harness.

## Errores no controlados

- Un error que escapa de un manejador de eventos ya no cierra la aplicación: `App.RegisterErrorHandlers` lo anota con su traza en `%LocalAppData%\RackPulse\logs\errors.log` (`Diagnostics/ErrorLog.cs`, máximo 1 MB más una copia anterior) y la app sigue abierta. Ante un fallo, ese archivo es la primera evidencia que hay que leer.
- No sustituye a tratar el error donde ocurre: un manejador `async void` nuevo debe capturar sus excepciones y avisar al usuario. Los diálogos se abren con `CommandFeedback.ShowSafeAsync`, que no lanza si la página ya no está en pantalla.
