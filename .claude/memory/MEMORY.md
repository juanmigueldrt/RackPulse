# Memoria del proyecto

Índice corto de lecciones recurrentes. Cada línea apunta a una ficha con origen, evidencia, fecha de última verificación y cuándo deja de valer. Abre la ficha solo si la tarea lo necesita. Los hechos estables del proyecto viven en `docs/`; aquí va lo que no se deduce del código y ya ha hecho perder tiempo.

Mecanismo de carga: `CLAUDE.md` indica leer este índice. Los traspasos temporales de tareas no van aquí (ver `docs/templates/task-handoff.md`).

- [Runtime de .NET 8 ausente](runtime-net8.md) — `dotnet test` y el `.exe` fallan sin él; usar `scripts/verify.ps1`.
- [XAML de WinUI: trampas conocidas](winui-xaml.md) — `Style.Resources` no existe; geometrías como `x:String`.
- [Verificar la interfaz de verdad](ui-verification.md) — un proceso vivo no prueba que la app arrancó; mirar la ventana.
- [Compilaciones en paralelo](parallel-builds.md) — `bin/` y `obj/` compartidos: una compilación a la vez.
- [Las compilaciones incrementales ocultan avisos](incremental-build-warnings.md) — «0 avisos» puede ser falso; contar con `--no-incremental`.
- [Migraciones de EF Core](ef-migrations.md) — no editar las confirmadas; cambios en una migración nueva.

Reglas de mantenimiento: máximo unas 130 líneas en este índice. Al verificar una ficha, actualiza su fecha. Si un hecho deja de ser cierto, elimina la ficha y su línea.
