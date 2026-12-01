@AGENTS.md

## Específico de Claude Code

- Memoria del proyecto: lee `.claude/memory/MEMORY.md` cuando la tarea toque compilación, tests, migraciones, tema o herramientas. Abre la ficha concreta solo si el índice la señala.
- En esta máquina el shell principal es PowerShell. El hook de RTK solo actúa sobre comandos del shell Bash, y puede recortar su salida (ver `AGENTS.md`).
