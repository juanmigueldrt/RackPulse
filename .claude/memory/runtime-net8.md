---
name: runtime-net8
origen: sesiones de desarrollo del 2026-11-28 y del 2026-12-01
evidencia: `dotnet --list-runtimes` muestra solo 10.0.x; `dotnet test RackPulse.sln --no-build` aborta; con `DOTNET_ROLL_FORWARD=Major` pasan 1247 tests
ultima_verificacion: 2026-12-02
invalidar_cuando: se instale el runtime de .NET 8 en la máquina, o los proyectos cambien de TFM
---

# Runtime de .NET 8 ausente

Los proyectos apuntan a `net8.0`, pero la máquina de desarrollo solo tiene el SDK y el runtime de .NET 10.

- **Compilar** funciona: el SDK 10 compila `net8.0`.
- **Tests:** el host de tests no arranca. Usa `pwsh scripts/verify.ps1`, que activa `DOTNET_ROLL_FORWARD=Major` solo para su proceso cuando falta el runtime 8.
- **App:** `RackPulse.App` es autocontenida (`SelfContained=true`) y lleva su propio runtime, por eso el `.exe` sí arranca.
- **Síntoma engañoso:** sin runtime, Windows abre un diálogo "You must install or update .NET". El proceso sigue vivo, así que parece que la app arrancó.
