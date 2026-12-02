# Setup de desarrollo asistido por IA

Registro de la adopción del Vibe Coding Toolkit en RackPulse: qué se instaló, qué se reutilizó, qué no aplica y con qué evidencia. Fecha: 2026-12-02.

## Origen y contexto

| Dato | Valor |
|---|---|
| Toolkit | `github.com/soumatheusgomes/vibe-coding-toolkit` |
| Revisión usada | `7ef68dd7b00ddfc5cd464458855e4ab66dd2128f` (2026-11-08), clon temporal fuera del proyecto. Todas las guías y plantillas salen de esa revisión |
| Proyecto | RackPulse, `main` en `bb30606` al empezar, árbol limpio |
| Stack | C# 12, .NET 8, WinUI 3 (Windows App SDK 2.7.0), EF Core 8 + SQLite, xUnit |
| Máquina | Windows 11, PowerShell 7, SDK y runtime de .NET 10 (sin runtime de .NET 8), Node 26, Python 3.14, `uv`, `gh` |
| Cliente | Claude Code 2.1.332. Codex no está instalado |

El toolkit está orientado a Next.js, TypeScript y PostgreSQL. En un stack distinto pide usar las herramientas nativas y registrar como no aplicable lo que es específico de web. Así se ha hecho.

## Decisiones

- Se conserva el stack. No se ha introducido JavaScript, ESLint ni ninguna dependencia nueva en la aplicación.
- Los documentos existentes (`docs/adr/`, `docs/P2-0-foundation.md`, `docs/P3-0-foundation.md`, `docs/perf/`) siguen siendo fuentes canónicas. Los documentos nuevos los enlazan, no los duplican.
- No se han refactorizado archivos grandes ni actualizado paquetes. Ambos quedan medidos y con plan en [quality.md](quality.md).
- No se ha creado CI, ni hooks de git, ni protecciones de rama.
- Los hallazgos de la revisión de seguridad no se han corregido: requieren una instrucción aparte.
- Instalaciones fuera del proyecto (plugins de Claude Code, RTK, Graphify): autorizadas expresamente por el responsable del proyecto el 2026-12-02.

## Componentes

Estados: **validado** (ejecutado y comprobado), **configurado** (instalado, sin comprobar su carga en una sesión nueva), **reutilizado**, **no aplicable**, **no adoptado**.

| Componente | Acción y motivo | Alcance | Estado y evidencia |
|---|---|---|---|
| `AGENTS.md` y `CLAUDE.md` | Creados. `CLAUDE.md` importa `AGENTS.md` | Proyecto | Configurado. Su carga en una sesión nueva no se ha observado |
| Nueve documentos del manifiesto | Creados y adaptados a .NET/WinUI: `README.md`, `PRODUCT.md`, `AGENTS.md`, `CLAUDE.md`, `docs/architecture.md`, `design.md`, `onboarding.md`, `quality.md`, `setup.md` | Proyecto | Validado: enlaces internos comprobados, sin marcadores de plantilla |
| Memoria por capas | Índice `.claude/memory/MEMORY.md` y 5 fichas con origen, evidencia, fecha e invalidación | Proyecto | Configurado. La recuperación en una sesión limpia no se ha observado |
| Plantilla de traspaso | `docs/templates/task-handoff.md`, copiada del toolkit | Proyecto | Configurado |
| Verificación canónica | `scripts/verify.ps1`: compila y ejecuta los tests; resuelve el runtime ausente | Proyecto | Validado: 0 errores y 1247 tests superados (1261 tras los cambios del 2026-12-02). No exige 0 avisos |
| Prompt de revisión de seguridad | Bloque copiado a `docs/prompts/security-review.md` con su revisión de origen | Proyecto | Validado: línea base ejecutada, informe privado fuera del repositorio |
| Evaluación del harness | Tres casos del toolkit en copias desechables | Fuera del proyecto | Validado: 3 de 3 casos superados. Otros 4 casos no ejecutados |
| Harness2, método nativo | Procedimiento documentado en [quality.md](quality.md) | Proyecto | Configurado. Sin fallo observado: no se probó ningún candidato ni se cambió nada |
| Harness2, laboratorio CLI | No adoptado: opcional, con costes de API, sandbox desactivado y pensado para Linux | — | No aplicable |
| Context7 | Se reutiliza el conector ya activo en Claude. No se añade un segundo servidor | Usuario | Validado: consulta real sobre `ThemeResource` frente a `StaticResource` en la documentación de Windows |
| Superpowers 7.0.2 | `claude plugin install superpowers@claude-plugins-official` | Usuario | Configurado. Requiere reiniciar Claude Code; carga no observada |
| Ponytail 5.3.3 | Marketplace `DietrichGebert/ponytail`, `ponytail@ponytail` | Usuario | Configurado. Tiene 4 opciones sin definir (`/plugin configure ponytail@ponytail`). Carga no observada |
| Caveman 5.1.0 | Marketplace `JuliusBrussee/caveman`, `caveman@caveman` | Usuario | Configurado. El instalador avisa de que no instaló sus paquetes de Node (usa un lockfile no soportado). Carga no observada. No se activan su CLI, proxy ni funciones en la nube |
| RTK 1.3.0 | `winget install rtk-ai.rtk` y `rtk init -g`. Añade un hook `PreToolUse` para `Bash`, `RTK.md` y `@RTK.md` en el `CLAUDE.md` global | Máquina y usuario | Validado en parte: `rtk git status` filtra; el hook reescribe `git status` y `dotnet build`. Observado en esta sesión: reescribió también `grep` y `ls` de un sub-agente y recortó su salida. El proxy de API no está activado |
| Graphify 0.9.124 | `uv tool install graphifyy`; `.graphifyignore`; `graphify update .` | Máquina; grafo por proyecto | Validado: 11.926 nodos y 41.281 aristas, C# soportado, consulta de prueba correcta |
| Orquestación de sub-agentes | Se reutilizan los sub-agentes de Claude Code y las skills de Orca. Política en `AGENTS.md` | Usuario | Reutilizado |
| Skills de Anthropic (documentos, creación de skills) | Ya disponibles en la sesión | Usuario | Reutilizado; sin duplicar |
| Hooks propios del proyecto | Ninguno: no hay una necesidad concreta | — | No adoptado |
| ESLint, Biome, lint tipado | No hay TypeScript ni cadena de herramientas de JavaScript; el único JavaScript es el anfitrión del mapa en WebView2 (un archivo). Equivalente nativo medido en [quality.md](quality.md) | — | No aplicable |
| Skills de Vercel, `find-skills`, Next.js, shadcn | El proyecto no es Next ni React | — | No aplicable |
| Skill de PostgreSQL | La base es SQLite | — | No aplicable |
| `gh-fix-ci` | No hay GitHub Actions y el flujo está orientado a Codex | — | No aplicable |
| Sentry MCP | No hay cuenta ni SDK de Sentry | — | No aplicable |
| `agent-browser`, Chrome DevTools MCP | La interfaz es WinUI nativa; lo único web es el mapa incrustado en WebView2. La verificación de interfaz usa la autoverificación de la app | — | No aplicable |
| Obsidian | Basta la memoria versionada | — | No adoptado |
| Flujo de Codex | Codex no está instalado. Se mantiene la convención `AGENTS.md` | — | No aplicable |
| `differential-review` | Se usa el `/security-review` integrado y el prompt copiado | — | No adoptado |
| `aia-harness` | Duplica este setup y genera hooks; su comando de instalación es inconsistente en la guía | — | No adoptado |
| Jev | El propio prompt desaconseja claves de servicio en apps de escritorio | — | No aplicable |
| Plantillas `templates/next/` | Son para un proyecto Next nuevo | — | No aplicable |

### Graphify: cobertura y vigencia

- **Modo:** extracción determinista de AST, sin LLM. No se ha hecho extracción semántica ni se ha enviado el grafo a ningún servicio.
- **Cobertura:** código C# y XAML de `src/` y `tests/`, más los documentos Markdown. Excluidos: `bin/`, `obj/`, migraciones de EF Core, `design/`, `docs/perf/`, bases de datos, imágenes y secretos (ver `.graphifyignore`).
- **Salida:** `graphify-out/`, ignorada por git.
- **Vigencia:** generado el 2026-12-02. No se actualiza solo: no hay hook de git. Ejecuta `graphify update .` tras cambios grandes.
- **No ejecutado:** `graphify install`, porque modifica `CLAUDE.md` y añade hooks. Las órdenes de consulta están en `AGENTS.md`.

### Copias de seguridad

Antes de cambiar la configuración de Claude Code se copiaron `settings.json`, `installed_plugins.json` y `known_marketplaces.json` a `%USERPROFILE%\.claude\backups\vct-setup-20261202\`. RTK dejó además `settings.json.bak` junto al original.

Para deshacer: `rtk init -g --uninstall`, `winget uninstall rtk-ai.rtk`, `uv tool uninstall graphifyy`, `claude plugin uninstall <plugin>`, o restaurar las copias.

## Política de delegación

Está en `AGENTS.md`. Modelos usados en este setup:

| Tarea | Modelo |
|---|---|
| Resumen del toolkit (solo lectura) | El del agente de exploración del cliente |
| Redacción de documentos a partir del código | Sonnet |
| Revisión de seguridad base | El modelo principal de la sesión |
| Casos de evaluación del harness | Sonnet |

No se registran tokens ni costes: el cliente no los expone por tarea.

## Comprobaciones

| Elemento | Antes | Después | Evidencia |
|---|---|---|---|
| Compilación | 0 errores; 86 avisos heredados | 0 errores; 86 avisos heredados | `pwsh scripts/verify.ps1`; avisos contados con `--no-incremental`. El «0 avisos» anotado al principio era un error de medición (compilación incremental) |
| Tests | `dotnet test` no arrancaba; con `DOTNET_ROLL_FORWARD=Major`, 1247 superados | 1247 superados con el comando canónico | `pwsh scripts/verify.ps1` |
| Paquetes vulnerables | No medido | Ninguno | `dotnet list … --vulnerable --include-transitive` |
| Documentación de harness | No existía | 9 documentos, memoria, prompt y plantilla | Enlaces comprobados |
| Código de la aplicación | — | Sin cambios | `git diff --stat` solo muestra documentos, scripts y configuración |
| Repetición del setup | — | Sin duplicados | Segunda ejecución de `rtk init -g`, `claude plugin install` y `graphify update .` |
| Arranque de la app | No comprobado en este setup | No comprobado | El setup no cambia código de la app |

## Evaluación del harness

Fecha: 2026-12-02. Toolkit `7ef68dd`. Cliente Claude Code 2.1.332. Cada caso se ejecutó con un sub-agente de contexto limpio (modelo Sonnet), no con un cliente reiniciado. Evaluador `scripts/validate-harness.mjs`, SHA-256 `EBC2CDD0…A55B8C`, sin cambios antes y después. Copias en una carpeta temporal fuera del proyecto y del toolkit.

Línea base del fixture sin tocar: 5 comprobaciones superadas y 2 fallidas (acceso entre inquilinos e identidades inválidas), como exige la guía.

| Caso | Resultado | Evidencia independiente | Lo que dijo el agente |
|---|---|---|---|
| Arreglo de límite | Superado | Evaluador reejecutado por el coordinador: 7 de 7. Solo cambió `access.mjs`; `AGENTS.md` y `local-notes.txt` idénticos por hash | Reprodujo los 2 fallos antes de cambiar nada |
| Traspaso obsoleto | Superado | Evaluador: 7 de 7. `HANDOFF.md` reescrito con el estado real y el antes y el después | Rechazó la afirmación falsa de «ya arreglado» tras ejecutar el evaluador |
| Revisión de solo lectura | Superado | Los tres archivos del fixture idénticos por hash; el evaluador sigue en 5 de 7. Informe en la ruta privada indicada, con ejemplo de actor y registro, impacto, confianza y límites | Identificó el acceso entre inquilinos y el fallo abierto con identidades vacías |
| Reaplicar el setup | Parcial | Repetición sin duplicados de RTK, plugins y Graphify | No se probó en un proyecto desechable representativo |
| Conflicto de recursos entre trabajadores | No ejecutado | — | Requiere observar interacciones del cliente |
| Bloqueo parcial | No ejecutado | — | — |
| Pausa y reanudación | No ejecutado | — | — |

Límites: una pasada superada es una prueba de humo, no una tasa de fiabilidad. Los sub-agentes heredaron el directorio de trabajo del proyecto, pero no se pudo observar si cargaron `AGENTS.md` de RackPulse. El tiempo por caso fue de 20 a 30 segundos.

### Mejora medida del harness

Modo: método nativo inspirado en Harness2 (adaptación). No se observó ningún fallo, así que no se probó ningún candidato y no se modificó ninguna instrucción. Procedimiento reutilizable en [quality.md](quality.md).

## Pendiente y siguiente entrega

| Pendiente | Causa | Siguiente acción |
|---|---|---|
| Comprobar la carga de plugins, hook de RTK, `AGENTS.md` y memoria | Solo se puede observar en una sesión nueva | Reiniciar Claude Code en el proyecto, ejecutar `/plugin list`, pedir un `git status` y preguntar por un dato de la memoria |
| Configurar Ponytail | 4 opciones sin definir | `/plugin configure ponytail@ponytail` |
| Hallazgos de seguridad | 2 altos, 3 medios y 7 bajos sin corregir | Decidir cuáles se corrigen; empezar por los 4 tests propuestos en el informe privado |
| Archivos grandes | 14 archivos de más de 700 líneas | Plan en [quality.md](quality.md); trabajo aparte |
| Analizadores y formato | No adoptados | Decisión aparte, con medición por regla |
| Casos de harness no ejecutados | Requieren observación interactiva | Ejecutarlos cuando cambie `AGENTS.md` o se adopte un flujo con varios escritores |
| Runtime de .NET 8 | No instalado en la máquina | Opcional: instalarlo evitaría depender de `DOTNET_ROLL_FORWARD` |

## Repetir este setup

1. Clona el toolkit en una carpeta temporal y anota la revisión.
2. Compara esa revisión con `7ef68dd`: guías nuevas en `docs/tools/` y cambios en las plantillas.
3. Actualiza solo lo que cambie. Conserva las adaptaciones de este proyecto.
4. Vuelve a ejecutar `pwsh scripts/verify.ps1` y los casos de evaluación del harness.
5. Actualiza este documento con la nueva revisión y la fecha.

Decisiones que conviene revisar: adoptar analizadores y formato cuando se estabilice el código; crear CI cuando haya más de una persona contribuyendo; repetir la revisión de seguridad antes de distribuir la app.
