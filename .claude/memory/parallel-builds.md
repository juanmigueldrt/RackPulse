---
name: parallel-builds
origen: olas de sub-agentes en M1, 2026-11-28
evidencia: `BuildProjectReferences=false` con `-p:Platform=x64` buscó las DLL de Contracts y Mock en `bin\x64\`, donde no existen
ultima_verificacion: 2026-11-28
invalidar_cuando: los proyectos usen directorios de salida aislados por agente o worktrees separados
---

# Compilaciones en paralelo

- Todos los agentes comparten `bin/` y `obj/`. Dos `dotnet build` a la vez sobre el mismo árbol provocan bloqueos de archivo y fallos transitorios.
- Regla: una sola compilación a la vez. Los agentes que solo escriben XAML o documentos no compilan; compila el coordinador al integrar.
- Compilar solo la app: `dotnet build src/RackPulse.App/RackPulse.App.csproj -p:Platform=x64`. No añadas `BuildProjectReferences=false`: las bibliotecas se compilan como `AnyCPU` y la app las busca en otra ruta.
- La solución compila `x64` por defecto. La app no tiene plataforma `x86`.
- Para trabajo realmente paralelo con compilación, usa worktrees separados.
