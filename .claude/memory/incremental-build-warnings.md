---
name: incremental-build-warnings
origen: setup del harness, 2026-12-02
evidencia: `dotnet build RackPulse.sln` informó «0 Advertencia(s)» varias veces; con `--no-incremental` aparecieron 86 avisos en RackPulse.App (84 MVVMTK0045, 2 CS0618), y `-warnaserror` rompió la compilación al tocar código de la app
ultima_verificacion: 2026-12-02
invalidar_cuando: el recuento de avisos de la app llegue a cero y el script use `-warnaserror`
---

# Las compilaciones incrementales ocultan avisos

- `dotnet build` solo repite los avisos de los proyectos que recompila. Si la app no cambió, sale «0 Advertencia(s)» aunque tenga avisos.
- Para contar avisos de verdad: `dotnet build src/RackPulse.App/RackPulse.App.csproj -p:Platform=x64 --no-incremental`.
- No afirmes «0 avisos» a partir de una compilación incremental.
- No añadas `-warnaserror` al script de verificación mientras existan los avisos heredados: rompe cualquier cambio en la app.
