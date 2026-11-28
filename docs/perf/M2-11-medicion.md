# M2-11 · Medición real y revisión de cierre de la Fase 1 UI (ORC-173)

> Fecha: 2026-11-28 · Build **Release x64**, `.exe` real sin depurador · Protocolo: ADR-002 §9
> Datos brutos: [`M2-11-resultados.json`](M2-11-resultados.json) · [`M2-11-autoverify.log`](M2-11-autoverify.log) ·
> [`M2-11-perf-dark.csv`](M2-11-perf-dark.csv) · [`M2-11-perf-light.csv`](M2-11-perf-light.csv) (copias de
> `%LOCALAPPDATA%\RackPulse\perf\perf-{dark|light}-20261128-160441-*.csv`).

## 1. Conclusión

| Umbral (ADR-002 §7) | Dark | Light | Resultado |
|---|---|---|---|
| `rack.load` < 500 ms (frío y todas las aperturas en caliente) | 1.173 ms en frío · p50 en caliente 1.106 ms · max 1.194 ms | p50 1.215 ms · max 1.350 ms | **NO CUMPLE** (≈ 2,2–2,7×) |
| `hover.frame` p95 < 16 ms | **13,44 ms** | **13,51 ms** | Cumple |
| `hover.handler` p95 < 16 ms | **2,01 ms** | **2,03 ms** | Cumple |

**Dictamen: «Activar Plan B»** (ADR-002 §7) **por la carga del rack de 42U**. El hover cumple con holgura con el Plan A,
pero la carga inicial del rack de 1.616 puertos tarda más del doble del umbral en esta máquina, y la mitigación previa de
ADR-002 §2 (quitar el `TextBlock` del número de puerto) se probó y apenas mejora (§5.3). Como el Plan B sustituye
precisamente la construcción de los puertos (`PortVisualFactory` y el interior de los chasis) y deja intactos el tooltip,
el diccionario de trazas y `RackDetailPage`, es la vía indicada. El orquestador debe abrir «M2-11b Plan B».

**Preparación para GATE-01 (ORC-174): apta para revisión visual y funcional, con la condición de carga pendiente.**
Las 26 vistas abren sin excepciones en Dark y en Light, las capturas reales están listas (§7) y en esta revisión se
corrigió un bloqueo grave del tooltip (§3.1) que, sin corregir, habría invalidado el GATE. Lo que no se cumple es el
umbral de carga de 42U, que GATE-01 debe aceptar como deuda conocida (Plan B) o bloquear hasta M2-11b.

## 2. Hardware y entorno reales

| Elemento | Valor |
|---|---|
| CPU | Intel Core i5-8265U @ 1,60 GHz (4 núcleos / 8 hilos, portátil serie U) |
| GPU | Intel UHD Graphics 620 (integrada, driver 30.0.101.1692) |
| RAM | 15,8 GB |
| Pantallas | Principal 3440×1440 @ 60 Hz (ventana de la prueba) · secundaria 1920×1080 @ 60 Hz |
| Escala | 125 % (`RasterizationScale = 1,25`) |
| Ventana | 1800×1163 px de cliente = **1440×930** px lógicos |
| SO | Windows 11 Pro 10.0.26300 · plan de energía «Equilibrado» · con corriente (AC) |
| Runtime | .NET 8.0.34 (autocontenido) · Windows App SDK 2.7.0 · x64 · `Debugger.IsAttached = false` |
| Cadencia de `CompositionTarget.Rendering` en reposo | 61 eventos/s (60 Hz) |

Diferencias con el escenario de ADR-002 §9: la ventana es de 1440×930 lógicos a escala 125 % en lugar de 1920×1080 a
100 %. Con el rack ajustado a alto (zoom 39 %) se pintan los 1.616 puertos, así que la carga mide el caso completo.

## 3. Auditoría de compilación y arquitectura

| Comprobación | Resultado |
|---|---|
| `dotnet build RackPulse.sln -c Release -p:Platform=x64` | **0 errores**, 73 advertencias, todas `MVVMTK0045` (campos `[ObservableProperty]` en lugar de propiedades parciales: `SettingsViewModel`, `UsersViewModel`, `ProjectDetailViewModel` y otros). No bloquean; se pueden migrar a propiedades parciales cuando el proyecto pase a C# 13. |
| `dotnet build RackPulse.sln -c Debug -p:Platform=x64` | **0 errores**, las mismas 73 advertencias `MVVMTK0045`. |
| `RackPulse.App` no usa tipos de `RackPulse.Mock` fuera de `App.xaml.cs` | Cumple. Solo `App.xaml.cs` tiene `using RackPulse.Mock;` y llama a `AddMockData()`. La verificación automática usa solo contratos (`IRackQueryService`, `ISiteQueryService`). |
| Sin EF Core, SQLite, migraciones ni repositorios de BD en `.csproj` / `.cs` | Cumple. Las únicas menciones son los comentarios «Fase 2: AddSqliteData()» de `App.xaml.cs`. |
| Sin colores hex fuera de `Themes/UniFiTheme.xaml` | Cumple en XAML y en código. La única coincidencia es el comentario de documentación `PortVisualFactory.cs:69` («`RpSurfaceColor` oscuro, #1C1F26»), que no es código. En C# solo aparecen `Colors.Transparent` / `Colors.Gray` como respaldo. |
| `RpLinkDownColor` / `RpLinkDownBrush` | Cumple. `Default` (Dark) `#FF5C5C`, `Light` `#D93636`, `HighContrast` → `SystemColorWindowTextColor`. Verificado también en ejecución (§6). |

### 3.1 Defectos encontrados y corregidos en esta revisión

1. **Bloqueo grave: `LayoutCycleException` en el tooltip del rack** (`Controls/Tooltip/PortTraceTooltip.xaml(.cs)`, ORC-170).
   `OnConnectorHostSizeChanged` fijaba `Line.Y2 = alto del host` en el conector discontinuo. Como la `Line` era hija
   directa del `Grid` del conector, su tamaño deseado (Y2 + trazo) hacía crecer el host 1 px, lo que volvía a lanzar
   `SizeChanged`, y así sin fin. Al pasar por un puerto con traza incompleta (conector discontinuo), WinUI lanzaba
   `LayoutCycleException: Layout cycle detected`. En uso normal esa excepción no se controla y **tira la aplicación**;
   en la verificación automática se vio así: tras unos 35 puertos el compositor dejaba de producir fotogramas
   (`CompositionTarget.Rendering` ya no se lanzaba) y todas las capturas posteriores salían idénticas.
   Para aislarlo se compararon tres casos: sin tooltip, 0 bloqueos; sin resaltado, mismo bloqueo; sin `ThemeShadow`, mismo bloqueo.
   **Corrección:** cada `Line` `S{0..3}ConnDash` va ahora dentro de un `Canvas` (tamaño deseado 0), así que ajustar `Y2`
   ya no cambia el alto del host. Tras el cambio: 6.464 hovers sin un solo fotograma perdido y 0 excepciones.
2. **Endurecimiento de `PortTooltipHost.OnTooltipSizeChanged`** (ORC-172). Llamaba a `Reposition()` → `Measure()`
   dentro del propio pase de layout. Ahora usa el tamaño ya calculado, solo escribe los offsets si cambian y difiere la
   recolocación con `DispatcherQueue.TryEnqueue`. Por sí solo no resolvía el punto 1, pero elimina otro ciclo posible.
3. **Etiqueta del sidebar desincronizada** (`IThemeService`, `ThemeService`, `ShellViewModel`). Se añadió
   `event EventHandler<ElementTheme>? ThemeChanged`, que se lanza solo si el tema cambia, y `ShellViewModel` se suscribe
   a él. Verificado: tras cambiar a Light por `IThemeService` (como hace `SettingsPage`), el botón muestra «Tema oscuro».

## 4. Instrumentación añadida (ORC-173)

- `Diagnostics/PerfReport.cs`: `count / min / p50 / p95 / max / mean` por métrica (percentil por rango más cercano) a
  partir de `PerfProbe.SnapshotSamples()`, más la exportación CSV a `%LOCALAPPDATA%\RackPulse\perf\perf-{theme}-{timestamp}.csv`
  con el resumen y las muestras brutas. Es un archivo de diagnóstico, no persistencia de datos.
- `Diagnostics/PerfSweepButton.cs`: botón «Barrido de hover», que `RackDetailPage` inserta en `PerfToolbarSlot` solo si
  `PerfProbe.IsEnabled`. Llama a `RackCanvas.ProbeHover` sobre todos los puertos, primero en orden de rejilla (equipos de
  arriba abajo, fila y columna) y después en orden aleatorio con semilla 42. Entre puertos espera un
  `CompositionTarget.Rendering`, usando un reloj de fotogramas persistente, y al final exporta el CSV. En cada puerto
  comprueba también que no haya más de un `Popup` y que la pareja quede resaltada.
- `Diagnostics/AutoVerifyRunner.cs`: solo se activa con **`RACKPULSE_PERF=1` + `RACKPULSE_AUTO_VERIFY=1`**. Sin esas
  variables no se engancha nada; se comprobó que la app arranca y responde con normalidad, sin el botón de barrido.
  Ejecuta la batería completa, captura la ventana con `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)` (incluye
  WebView2 y el `Popup`, con `RenderTargetBitmap` como respaldo), escribe JSON, registro y CSV, y termina con `Application.Exit()`.
  Variables opcionales para diagnóstico: `RACKPULSE_CAPTURE_DIR`, `RACKPULSE_REPORT_DIR`, `RACKPULSE_WARM_OPENS`,
  `RACKPULSE_SWEEP_LIMIT` y `RACKPULSE_SKIP_TOUR`.
- `RackCanvas.IsPortHighlighted(PortId)` (`internal`) y `RackDetailPage.Canvas` (`internal`) existen solo para la verificación.
- Métricas informativas nuevas: `rack.open.wall` (de `NavigateTo` al primer fotograma *después* del primer layout) y
  `sweep.frame.wait` (espera real de fotograma entre puertos).

Reproducir (PowerShell):

```powershell
$env:RACKPULSE_PERF='1'; $env:RACKPULSE_AUTO_VERIFY='1'
$env:RACKPULSE_CAPTURE_DIR='C:\Users\Agora\Documents\Proyectos\RackPulse\docs\perf\screenshots'
& 'src\RackPulse.App\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\RackPulse.App.exe'   # ≈ 4 min, sale sola
```

## 5. Mediciones (RACK-PERF-42U · 42U · 34 equipos · 1.616 puertos)

Procedimiento: 1 apertura en frío y 10 en caliente en Dark (Racks → detalle), barrido de 3.232 hovers en Dark, cambio a
Light **con el rack abierto**, barrido de 3.232 hovers en Light y 10 aperturas en caliente en Light. Unidades: ms.

### 5.1 Tema Dark

| Métrica | n | min | p50 | p95 | max | media |
|---|---:|---:|---:|---:|---:|---:|
| `rack.load` (frío + 10 en caliente) | 11 | 999,2 | 1.113,4 | 1.193,6 | 1.193,6 | 1.109,6 |
| ↳ en frío | 1 | — | — | — | **1.173,0** | — |
| ↳ en caliente | 10 | 999,2 | 1.106,1 | — | 1.193,6 | — |
| `rack.load.data` | 11 | 0,010 | 0,012 | 0,386 | 0,386 | 0,046 |
| `rack.load.build` | 11 | 780,6 | 891,1 | 954,1 | 954,1 | 876,6 |
| `hover.handler` | 3.232 | 0,64 | 1,72 | **2,01** | 11,04 | 1,64 |
| `hover.frame` | 3.232 | 2,27 | 11,86 | **13,44** | 15,93 | 11,74 |
| `rack.open.wall` (informativa) | 11 | 3.058 | 3.181 | 3.279 | 3.279 | 3.175 |
| `sweep.frame.wait` (informativa) | 3.232 | 4,15 | 14,93 | 17,52 | 21,20 | 14,96 |

### 5.2 Tema Light

| Métrica | n | min | p50 | p95 | max | media |
|---|---:|---:|---:|---:|---:|---:|
| `rack.load` (10 en caliente) | 10 | 1.127,7 | 1.214,7 | 1.349,7 | 1.349,7 | 1.226,2 |
| `rack.load.data` | 10 | 0,008 | 0,008 | 0,035 | 0,035 | 0,011 |
| `rack.load.build` | 10 | 767,8 | 855,2 | 924,4 | 924,4 | 860,2 |
| `hover.handler` | 3.232 | 0,63 | 1,72 | **2,03** | 55,73 | 1,70 |
| `hover.frame` | 3.232 | 1,68 | 11,79 | **13,51** | 56,57 | 11,75 |
| `rack.open.wall` (informativa) | 10 | 3.406 | 3.473 | 3.571 | 3.571 | 3.492 |
| `sweep.frame.wait` (informativa) | 3.232 | 5,05 | 14,92 | 17,50 | 61,64 | 14,98 |

El máximo de 56 ms en Light es un caso aislado (probablemente una recolección de basura): el p95 no se mueve.

### 5.3 Lectura honesta de los números

- **Carga.** `rack.load.data` es despreciable (< 0,4 ms, mock en memoria). El coste está en `rack.load.build`
  (≈ 0,55 ms por puerto, unos 7 elementos XAML por puerto) y en el primer layout. Además, `rack.load` termina en el
  `Rendering` que *precede* al primer pase de layout y render del lienzo, así que **infravalora** lo que ve el usuario:
  `rack.open.wall`, de la navegación al primer fotograma ya pintado, es de **≈ 3,2 s en Dark y ≈ 3,5 s en Light**.
- **Mitigación de ADR-002 §2 probada.** Se hizo una prueba A/B en el mismo binario quitando el `TextBlock` del número
  del árbol de cada puerto. Resultado: `rack.load` de ≈ 1.150 ms a ≈ 1.107 ms de media (–4 %), muy lejos de 500 ms.
  **No se ha dejado aplicada**: empeora la lectura del frontal sin acercarse al umbral, y el Plan B sustituye esa misma
  capa. Las pruebas de quitar el `ThemeShadow`, el tooltip o el resaltado fueron solo de diagnóstico (§3.1) y no
  cambiaron el código entregado.
- **Hover.** `hover.handler` p95 ≈ 2 ms confirma el diseño O(1). `hover.frame` cierra en el siguiente
  `CompositionTarget.Rendering` y, con el reloj de fotogramas activo a 60 Hz, está acotado por el intervalo de vsync
  (16,7 ms). Su p95 de 13,4–13,5 ms cumple, pero el margen depende de la cadencia de 60 Hz. El tiempo hasta que la
  continuación vuelve a ejecutarse (`sweep.frame.wait`) tiene un p95 de 17,5 ms.
- **No ejecutado:** el paso 3 de §9, 60 s de barrido manual con el ratón real a zoom 1 y 0,5. La sesión era automática
  y no se movió el ratón físico. Queda pendiente para GATE-01, porque mide además el hit-testing del framework.

## 6. Comprobaciones funcionales (misma ejecución)

| Comprobación | Resultado |
|---|---|
| Un solo `Popup` (`VisualTreeHelper.GetOpenPopupsForXamlRoot`) | **Cumple**: máximo 1 en los 6.464 hovers y en los hovers de las capturas. |
| Sin parpadeo entre puertos contiguos | **Cumple** como aproximación automática: 0 fotogramas sin tooltip en el barrido en orden de rejilla y en el aleatorio, en ambos temas. El parpadeo visual con ratón real queda para la prueba manual. |
| El tooltip no se cierra al entrar en él | **No verificado / discrepancia**: `PortTooltipHost` crea el `Popup` y el `PortTraceTooltip` con `IsHitTestVisible = false`, así que el puntero no puede «entrar» en el tooltip. ADR-002 §5 pide que entrar en el tooltip cancele el cierre, para seleccionar texto o pulsar «Ver traza completa». Decisión pendiente para ORC-172 o GATE-01. |
| Resaltado de la pareja | **Cumple**: 2.620 comprobaciones por tema y 0 fallos. También en RACK-CPD-01, SW-Core-01 p14 ↔ PP-01 p14. |
| `RpLinkDownColor` Dark / Light | **Cumple**: el recurso y la `PortBrushPalette` resuelta en el lienzo dan `#FF5C5C` en Dark y `#D93636` en Light. |
| Cambio de tema con el rack abierto | **Cumple**: misma instancia de página, 0 recargas (`rack.load` no vuelve a medir), `RackCanvas.ActualTheme = Light` y etiqueta del sidebar sincronizada («Tema oscuro»). |
| 8 casos del mock | **Cumple**: `TooltipGalleryPage` muestra «8 de 8 casos cargados» en Dark y en Light. |
| Navegación completa (M2 + 10 módulos) | **Cumple**: 26 visitas, todas `ok`, 0 excepciones no controladas y 0 errores. Se recorrieron Racks, Detalle de rack (42U y 24U), Rosetas, Equipos, Locales (mapa WebView2), Plano, Editor de plano (4 cables UTP en L), Rack en plano, Editor de rack, LAN/VLAN, WLAN, Asignación de puertos, Recursos, Actividad, Librería, Proyectos, Usuarios, Configuración, Pagos y Galería de tooltips. |

Observaciones visuales menores, sin corregir porque quedan fuera del alcance:

- `TooltipGalleryPage` corta la cuarta columna a 1440 px lógicos.
- En el Editor de plano, los rótulos de las rosetas densas (RP-xx-yy) se solapan entre sí.
- Con `RACKPULSE_PERF=1`, la lista de Racks muestra también `RACK-PERF-42U`. Es lo esperado: el mock lo añade solo en modo perf.

## 7. Catálogo de capturas reales (`docs/perf/screenshots/`)

Todas tienen 1800×1163 px y salen del `.exe` Release x64 con `PrintWindow(PW_RENDERFULLCONTENT)`: ventana real,
incluidos el `Popup` del tooltip y el WebView2 del mapa.

| Archivo | Contenido |
|---|---|
| `dark-01-racks.png` | Lista de racks |
| `dark-02-rack-detail-42u-cpd01-hover.png` | RACK-CPD-01 (42U) con hover real en SW-Core-01 p14: tooltip completo y pareja PP-01 p14 resaltada |
| `dark-03-rack-detail-24u-p101.png` | RACK-P1-01 (24U) |
| `dark-04-tooltip-gallery.png` | Galería de `PortTraceTooltip`: 8 casos |
| `dark-05-outlets.png` · `dark-06-endpoints.png` | Rosetas · Equipos finales |
| `dark-07-sites-map.png` | Locales con mapa MapLibre (WebView2) |
| `dark-08-floor-plan.png` · `dark-09-floor-plan-editor-utp.png` | Plano de planta · Editor con 4 cables UTP ortogonales en L |
| `dark-10-rack-on-plan.png` · `dark-11-rack-editor.png` | Rack en plano · Editor de rack Front/Back |
| `dark-12-networks.png` · `dark-13-wlan.png` · `dark-14-port-assignment.png` | LAN/VLAN · WLAN · Asignación de puertos |
| `dark-15-resources.png` · `dark-16-activity.png` | Recursos · Actividad / Logs |
| `dark-17-device-library.png` · `dark-18-projects.png` · `dark-19-users.png` | Librería · Proyectos · Usuarios y permisos |
| `dark-20-settings.png` · `dark-21-billing.png` | Configuración · Pagos y suscripciones |
| `light-01-rack-detail-42u-cpd01-hover.png` | RACK-CPD-01 (42U) con tooltip, en Light |
| `light-02-tooltip-gallery.png` | Galería de los 8 casos en Light |
| `light-03-sites-map.png` | Mapa en Light |
| `light-04-racks.png` · `light-05-settings.png` | Racks y Configuración en Light |
| `perf-42u-dark.png` · `perf-42u-light.png` | RACK-PERF-42U (1.616 puertos) con tooltip, en Dark y en Light (el de Light se tomó tras cambiar de tema con el rack abierto) |

## 8. Archivos creados o modificados

- **Nuevos:** `src/RackPulse.App/Diagnostics/PerfReport.cs`, `PerfSweepButton.cs`, `AutoVerifyRunner.cs`;
  `docs/perf/M2-11-medicion.md`, `M2-11-resultados.json`, `M2-11-autoverify.log`, `M2-11-perf-dark.csv`,
  `M2-11-perf-light.csv` y `docs/perf/screenshots/*.png` (28 capturas).
- **Modificados:** `App.xaml.cs` (arranque de la verificación solo con las dos variables); `Services/IThemeService.cs`,
  `Services/ThemeService.cs` y `ViewModels/ShellViewModel.cs` (`ThemeChanged`); `Views/RackDetailPage.xaml.cs`
  (botón en `PerfToolbarSlot` y accesor `Canvas`); `Controls/Rack/RackCanvas.cs` (`IsPortHighlighted`);
  `Controls/Tooltip/PortTraceTooltip.xaml(.cs)` (corrección del ciclo de layout); `Controls/Tooltip/PortTooltipHost.cs`
  (recolocación sin `Measure` dentro de `SizeChanged`).
- Sin cambios en `PerfProbe.cs`, en el mock ni en los contratos. Sin SQLite ni EF Core. Sin commits.

## 9. Pendiente

1. **M2-11b Plan B** (ADR-002 §7) para la carga de 42U. Volver a medir con este mismo runner (`RACKPULSE_AUTO_VERIFY=1`).
2. Barrido manual con ratón real, 60 s a zoom 1 y 0,5 (§9, paso 3), durante GATE-01.
3. Decidir sobre el tooltip interactivo (`IsHitTestVisible = false` frente a ADR-002 §5).
4. Migrar los campos `[ObservableProperty]` a propiedades parciales (`MVVMTK0045`), sin urgencia.
