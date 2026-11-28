# M2-11 · Medición real y revisión de cierre de la Fase 1 UI (ORC-173) · Plan B activo (M2-11b)

> Fecha: 2026-11-28 · Build **Release x64**, `.exe` real sin depurador · Protocolo: ADR-002 §9
> Datos brutos (Plan B, ejecución de las 16:37): [`M2-11-resultados.json`](M2-11-resultados.json) ·
> [`M2-11-autoverify.log`](M2-11-autoverify.log) · [`M2-11-perf-dark.csv`](M2-11-perf-dark.csv) ·
> [`M2-11-perf-light.csv`](M2-11-perf-light.csv) (copias de
> `%LOCALAPPDATA%\RackPulse\perf\perf-{dark|light}-20261128-163937-*.csv`).
> Los números del Plan A (ejecución de las 16:04) se conservan en las tablas comparativas de §5.

## 1. Conclusión

| Umbral (ADR-002 §7) | Plan A · Dark | Plan A · Light | **Plan B · Dark** | **Plan B · Light** | Resultado Plan B |
|---|---|---|---|---|---|
| `rack.load` < 500 ms (frío y todas las aperturas en caliente) | 1.173 ms frío · p50 1.106 · max 1.194 | p50 1.215 · max 1.350 | **388 ms frío · p50 269 · max 309** | **p50 286 · max 318** | **Cumple** (máx. absoluto 388 ms) |
| `hover.frame` p95 < 16 ms | 13,44 ms | 13,51 ms | **14,74 ms** | **14,71 ms** | **Cumple** |
| `hover.handler` p95 < 16 ms | 2,01 ms | 2,03 ms | **2,46 ms** | **2,44 ms** | **Cumple** |
| `rack.open.wall` (informativa) | p50 3.181 ms | p50 3.473 ms | **p50 671 ms** | **p50 712 ms** | −79 % |

**Dictamen: «Plan B activo — todos los umbrales cumplidos, listo para GATE-01».**

El Plan B de ADR-002 §7 está implementado. Los conectores, LED, puntos PoE, marcas ámbar y resaltados de los 1.616
puertos son `SpriteVisual` de `Microsoft.UI.Composition`, y el hover se resuelve con hit-testing matemático en el
`PointerMoved` de cada chasis. El rack de 42U pasa de **≈ 10.500 a ≈ 2.000 elementos XAML** y la carga baja de
≈ 1,1–1,35 s a **≈ 0,22–0,39 s** en ambos temas. El hover sigue cumpliendo con el mismo camino de tooltip y de
resaltado de pareja. El cambio de tema con el rack abierto tarda **2,6 ms en total** para los 34 chasis, sin recargar.

Lo que no cambia y GATE-01 debe tener en cuenta: el barrido manual con ratón físico de 60 s a zoom 1 y 0,5 (§9, paso 3).
Se ha sustituido por una prueba automática con **entrada real del sistema** (`SendInput`, §6), y la decisión sobre el
tooltip interactivo sigue abierta (§9).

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
| Cadencia de `CompositionTarget.Rendering` en reposo | 60 eventos/s (60 Hz) |

Diferencias con el escenario de ADR-002 §9: la ventana es de 1440×930 lógicos a escala 125 % en lugar de 1920×1080 a
100 %. Con el rack ajustado a alto (zoom 39 %) se pintan los 1.616 puertos, así que la carga mide el caso completo.

## 3. Auditoría de compilación y arquitectura (Plan B)

| Comprobación | Resultado |
|---|---|
| `dotnet build RackPulse.sln -c Release -p:Platform=x64` | **0 errores**, 73 advertencias, todas `MVVMTK0045` y anteriores a este cambio. El Plan B no añade ninguna. |
| `dotnet build RackPulse.sln -c Debug -p:Platform=x64` | **0 errores**, las mismas 73 advertencias `MVVMTK0045`. |
| `RackPulse.App` no usa tipos de `RackPulse.Mock` fuera de `App.xaml.cs` | Cumple. Ningún `.cs` ni `.xaml` de la app menciona `Mock` salvo `App.xaml.cs`. |
| Sin EF Core, SQLite, migraciones ni repositorios de BD | Cumple. Solo aparecen los comentarios «Fase 2: AddSqliteData()» de `App.xaml.cs`. |
| Sin colores hex fuera de `Themes/UniFiTheme.xaml` | Cumple. Los pinceles de composición salen de los tokens `Rp*` (`PortBrushPalette` → `CompositionPortPalette`). Quedan el comentario de `PortVisualFactory.cs` («`RpSurfaceColor` oscuro, #1C1F26») y los valores esperados `#FF5C5C` / `#D93636` que `AutoVerifyRunner.CheckLinkDown` compara con el recurso real. Ninguno de los dos pinta nada. |
| Sin `XamlReader.Load` por chasis | Cumple. `ChassisBase` hereda de `Canvas`, sin `ControlTemplate`, `XamlReader` ni `ApplyTemplate`. Todos los chasis comparten un único `Compositor`. |
| `RpLinkDownColor` / `RpLinkDownBrush` | Cumple. El color resuelto en ejecución es `#FF5C5C` en Dark y `#D93636` en Light (§6). |

### 3.1 Defectos encontrados y corregidos en la revisión M2-11 (Plan A, siguen corregidos)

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


## 4. Implementación del Plan B (M2-11b)

### 4.1 Diseño

- **`ChassisBase : Canvas`** (`Controls/Chassis/ChassisBase.cs`). Ya no es un `Control` con plantilla `XamlReader`:
  el frontal se construye al asignar `Device`. Hijos XAML del chasis, en este orden de pintado:
  1. Marco: cuerpo, orejas, ranuras, nombre y modelo, más la decoración de cada subclase.
  2. Un **único host de composición**: un `Canvas` de 0×0 con `ElementCompositionPreview.SetElementChildVisual`
     → `ContainerVisual`.
  3. Una capa XAML de números por cada capa de puertos, por encima de los sprites para que el fondo del resaltado no
     tape el número.
- **Capas de puertos** (`CreatePortLayer(left, top, scale)`): un `ContainerVisual` con una sola escala compartida por
  chasis (0,625 en los switches de 1U) y un `Canvas` de números con la misma escala. Nunca hay un transform por puerto.
- **Puerto activo** (`AddPort`, RJ45/SFP+): un `ContainerVisual` con:
  - la silueta del conector en 4 `SpriteVisual` (en RJ45, trazo de 1 px y pestaña del clip opuesta al número; en
    SFP+, marco y boca);
  - el LED de estado;
  - el punto PoE, con recorte circular `CompositionGeometricClip`.
  
  El marco de acento y el fondo elevado del resaltado se crean **la primera vez** que el puerto se resalta.
- **Puerto pasivo** (`AddPassivePort`, paneles 1U/2U): cuerpo de conector plano (`RpTextSecondary` si está ocupado,
  `RpPortFree` si no) y marca ámbar (`RpPoeBrush`), visible solo en `Down`. No tiene LED.
- **`CompositionPortPalette`** (`Controls/Ports/CompositionPortPalette.cs`): 11 `CompositionColorBrush` por chasis
  (`Surface`, `Elevated`, `Border`, `LinkUp`, `LinkDown`, `PortFree`, `Poe`, `Accent`, `TextSecondary`, `Canvas` y
  `Socket`), resueltos desde `PortBrushPalette`. En `ActualThemeChanged` solo se reescribe su `.Color` y el de los dos
  `SolidColorBrush` XAML compartidos de los números (secundario y primario). No se recorre ningún puerto.
- **`PortBrushPalette.ResolveShared`**: la resolución de tokens se cachea por tema y alto contraste, así que los 34
  chasis comparten una sola resolución. `RackCanvas` se la pasa a `ChassisFactory.Create(device, palette)`.
- **Hit-testing O(1)** (`PortHitCell`: `PortId`, `PortDto`, `Rect BoundsInChassis`, sprites, `TextBlock`, estado):
  1. En `PointerMoved`, `e.GetCurrentPoint(this).Position` se descarta primero contra el rectángulo que envuelve todas
     las celdas.
  2. Después se recorren como mucho 52 celdas.
  3. Si cambia el puerto, se lanza `PortHoverEnded` del anterior y luego `PortHoverStarted` del nuevo.
     `PointerExited`, `PointerCanceled` y `PointerCaptureLost` cierran el hover activo.
  
  Coste medido: **1,5 µs por consulta** (§6).
- **Clic**: `RackCanvas.OnCanvasTapped` localiza el chasis por la Y y resuelve el puerto con
  `ChassisBase.HitTestPort(e.GetPosition(chassis))`, para `PortSelected` y `DeviceInvoked`. Ya no recorre el árbol
  visual.
- **Tooltip**:
  - `PortHoverEventArgs(PortId, Anchor, Rect? AnchorBounds = null)`. El ancla es el chasis y `AnchorBounds` es la
    celda del puerto en sus coordenadas.
  - `PortTooltipHost.Show(trace, anchor, Rect? localBounds)` transforma la celda con
    `anchor.TransformToVisual(null).TransformBounds(...)`, que incluye el zoom, y coloca el tooltip a 8 px sin taparla.
    Se mantiene la sobrecarga `Show(trace, anchor)`.
  - `RackCanvas.ProbeHover` usa exactamente esa pareja ancla + celda.
  - `RackCanvas.GetPortVisual(id)` devuelve ahora el chasis (el ancla) y hay un `TryGetPortBounds(id, out Rect)` nuevo.
- **`RackFrame`**: no tenía cientos de `Ellipse`. Los orificios solo se dibujan en las U libres (16 en el rack de
  prueba), pero las 43 marcas de la regla pasan a **una sola `Path`** (`GeometryGroup`).
- **Sin cambios** en `PortTraceTooltip`, en el diccionario de trazas, en el antiparpadeo de 80 ms ni en el flujo de
  `RackDetailPage`. La única línea cambiada en `RackDetailPage` pasa `e.AnchorBounds` al tooltip.

### 4.2 Tamaño del árbol (RACK-PERF-42U)

| | Plan A | Plan B |
|---|---:|---:|
| Elementos XAML del lienzo | ≈ 10.500 (6–8 por puerto + marco) | **≈ 2.000** (1 `TextBlock` por puerto + ≈ 10 por chasis + bastidor) |
| Visuales de composición de puertos | 0 | ≈ 7.800 `SpriteVisual`/`ContainerVisual` (sin layout ni medida) |
| Pinceles por chasis | 14 XAML | 11 `CompositionColorBrush` + 2 `SolidColorBrush` |

### 4.3 Medidas que se probaron y se descartaron

Con el Plan B, los 1.616 `TextBlock` de números son el mayor coste que queda: unos 0,03 ms por puerto al crearlos y
unos 300 ms de `rack.open.wall` en el primer layout y render, según una prueba A/B que construía el rack sin números.
Se valoró rasterizarlos en un atlas compartido (`CompositionVisualSurface`). Se descartó porque el texto se vería
borroso a zoom > 1 y se perdería el render nítido de XAML, que el encargo exige mantener. Los umbrales se cumplen con
margen sin esa medida.

## 4b. Instrumentación (ORC-173, ampliada en M2-11b)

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
- M2-11b añade a `AutoVerifyRunner`: la comprobación del hit-testing matemático (centro de las 1.616 celdas y un punto
  de oreja por chasis), el hover con puntero real (`SendInput` absoluto, con la ventana en primer plano
  `IsAlwaysOnTop` solo durante la prueba y el cursor restaurado al final) y la métrica `chassis.theme`.
- Métricas informativas nuevas: `rack.open.wall` (de `NavigateTo` al primer fotograma *después* del primer layout) y
  `sweep.frame.wait` (espera real de fotograma entre puertos).

Reproducir (PowerShell):

```powershell
$env:RACKPULSE_PERF='1'; $env:RACKPULSE_AUTO_VERIFY='1'
$env:RACKPULSE_CAPTURE_DIR='C:\Users\Agora\Documents\Proyectos\RackPulse\docs\perf\screenshots'
& 'src\RackPulse.App\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\RackPulse.App.exe'   # ≈ 4 min, sale sola
```


## 5. Mediciones (RACK-PERF-42U · 42U · 34 equipos · 1.616 puertos)

Procedimiento idéntico al del Plan A: 1 apertura en frío y 10 en caliente en Dark (Racks → detalle), barrido de 3.232
hovers en Dark, comprobaciones de hit-testing y de puntero real, cambio a Light **con el rack abierto**, barrido de
3.232 hovers en Light y 10 aperturas en caliente en Light. Unidades: ms.

### 5.1 Comparativa Plan A → Plan B

| Métrica | Plan A Dark | **Plan B Dark** | Plan A Light | **Plan B Light** | Mejora |
|---|---:|---:|---:|---:|---:|
| `rack.load` en frío | 1.173,0 | **388,1** | — | — | −67 % |
| `rack.load` en caliente p50 | 1.106,1 | **268,8** | 1.214,7 | **285,7** | −76 % |
| `rack.load` en caliente max | 1.193,6 | **308,8** | 1.349,7 | **317,7** | −74 / −76 % |
| `rack.load.build` p50 | 891,1 | **160,1** | 855,2 | **160,5** | −82 % |
| `rack.open.wall` p50 | 3.181 | **671** | 3.473 | **712** | −79 % |
| `rack.open.wall` max | 3.279 | **814** | 3.571 | **730** | −75 / −80 % |
| `hover.handler` p95 | 2,01 | **2,46** | 2,03 | **2,44** | = (≪ 16) |
| `hover.frame` p95 | 13,44 | **14,74** | 13,51 | **14,71** | ver §5.4 |
| Cambio de tema con el rack abierto (34 chasis) | recorre 1.616 puertos | **2,56 ms en total** (máx. 0,28 ms por chasis) | | | |

### 5.2 Plan B · tema Dark

| Métrica | n | min | p50 | p95 | max | media |
|---|---:|---:|---:|---:|---:|---:|
| `rack.load` (frío + 10 en caliente) | 11 | 244,2 | 269,9 | 388,1 | **388,1** | 279,0 |
| ↳ en frío | 1 | — | — | — | **388,1** | — |
| ↳ en caliente | 10 | 244,2 | 268,8 | — | 308,8 | — |
| `rack.load.data` | 11 | 0,011 | 0,013 | 0,378 | 0,378 | 0,047 |
| `rack.load.build` | 11 | 132,0 | 160,1 | 249,1 | 249,1 | 162,2 |
| `hover.handler` | 3.232 | 0,60 | 1,62 | **2,46** | 24,94 | 1,69 |
| `hover.frame` | 3.232 | 1,63 | 13,47 | **14,74** | 25,57 | 13,34 |
| `rack.open.wall` (informativa) | 11 | 637,0 | 670,7 | 814,3 | 814,3 | 684,0 |
| `sweep.frame.wait` (informativa) | 3.232 | 2,70 | 14,98 | 17,13 | 34,26 | 14,92 |

### 5.3 Plan B · tema Light

| Métrica | n | min | p50 | p95 | max | media |
|---|---:|---:|---:|---:|---:|---:|
| `rack.load` (10 en caliente) | 10 | 220,8 | 285,7 | 317,7 | **317,7** | 284,8 |
| `rack.load.data` | 10 | 0,008 | 0,010 | 0,019 | 0,019 | 0,012 |
| `rack.load.build` | 10 | 100,1 | 160,5 | 191,0 | 191,0 | 154,2 |
| `hover.handler` | 3.232 | 0,59 | 1,61 | **2,44** | 25,03 | 1,65 |
| `hover.frame` | 3.232 | 1,04 | 13,48 | **14,71** | 25,52 | 13,32 |
| `rack.open.wall` (informativa) | 10 | 642,5 | 712,0 | 729,5 | 729,5 | 698,1 |
| `sweep.frame.wait` (informativa) | 3.232 | 2,38 | 15,02 | 17,20 | 31,77 | 14,95 |
| `chassis.theme` (refresco de tema por chasis) | 340 | 0,058 | 0,066 | 0,130 | 0,252 | 0,078 |

Los máximos de unos 25 ms en hover son casos aislados (probablemente recolecciones de basura) y no mueven el p95.
`chassis.theme` incluye el cambio de tema con el rack abierto (34 muestras) y el ajuste de la paleta de cada chasis al
entrar en el árbol en las aperturas en Light. Cada una cambia solo colores, en unos 0,07 ms.

### 5.4 Lectura honesta de los números

- **Carga.** `rack.load.build` baja de ≈ 870 a ≈ 160 ms. De esos, unos 0,05 ms por puerto activo son sprites, unos
  0,03 ms son su `TextBlock` y el resto es el marco XAML de los 34 chasis. Lo que queda de `rack.load` (≈ 110 ms) es
  navegación, creación de la página y primer fotograma, que no dependen del rack. `rack.open.wall`, de la navegación al
  primer fotograma ya pintado, baja de 3,2–3,5 s a **0,64–0,81 s**. Unos 300 ms de esa cifra son el primer layout y
  render de los 1.616 números (§4.3).
- **El frío es la apertura más lenta** (388 ms, con JIT del primer uso de los tipos). Aun así le quedan 112 ms de
  margen. La apertura más lenta en caliente es de 318 ms (Light).
- **`hover.frame` sube de 13,4 a 14,7 ms aunque el trabajo por hover es igual o menor.** Es un efecto de cómo se
  mide, no una regresión:
  - `hover.frame` cierra en el **siguiente** `CompositionTarget.Rendering`. El barrido lanza cada hover justo después
    de un `Rendering`, al reanudarse su `await`.
  - Con el Plan A, el fotograma anterior tardaba más en procesarse (más elementos que repintar), así que el hover
    empezaba más tarde dentro del intervalo de vsync y la espera hasta el siguiente `Rendering` era más corta.
  - Con el Plan B, el fotograma se despacha antes, el hover empieza antes y la espera al siguiente vsync (16,7 ms) se
    acerca a un fotograma completo.
  - El coste real del manejador (`hover.handler`, que incluye el tooltip) no cambia: p95 ≈ 2,4 ms. Con un fotograma
    perdido la métrica saltaría a unos 33 ms, y no ocurre ni una vez en las 6.464 muestras (0 esperas agotadas).
  - El p95 de 14,7 ms cumple con 1,3 ms de margen respecto a 16 ms, pero ese margen depende de la cadencia de 60 Hz.
- **Hit-testing.** 1,5 µs por consulta, incluido el bucle de la prueba. Es despreciable frente al presupuesto de 16 ms.

## 6. Comprobaciones funcionales (misma ejecución)

| Comprobación | Resultado |
|---|---|
| Hit-testing matemático: el centro de cada celda devuelve su puerto | **Cumple**: 1.616 de 1.616 y 0 fallos. Un punto en la oreja de montaje de cada chasis devuelve nulo (0 falsos positivos). Coste: 1,54 µs por consulta. |
| Hover con **entrada real del sistema** (`SendInput`, movimiento absoluto del puntero) | **Cumple**: 18 de 18 puertos (inicio, mitad y final de 2 routers, 2 switches y 2 paneles) detectados por `PointerMoved` → hit-testing → `RackCanvas`, con el tooltip abierto en los 18. Ningún punto quedó tapado por otra ventana (`WindowFromPoint`). |
| Un solo `Popup` (`VisualTreeHelper.GetOpenPopupsForXamlRoot`) | **Cumple**: máximo 1 en los 6.464 hovers del barrido, en los 18 con puntero real y en los de las capturas. |
| Sin parpadeo entre puertos contiguos | **Cumple** como aproximación automática: 0 fotogramas sin tooltip en los dos órdenes y en los dos temas. El tooltip se coloca junto a la celda del puerto (`AnchorBounds`), no junto al chasis entero. |
| El tooltip no se cierra al entrar en él | **Sin cambios respecto al Plan A / discrepancia**: el `Popup` sigue con `IsHitTestVisible = false` (ADR-002 §5 pide que sea interactivo). Decisión pendiente para ORC-172 o GATE-01. |
| Resaltado de la pareja | **Cumple**: 2.620 comprobaciones por tema y 0 fallos. También en RACK-CPD-01, SW-Core-01 p14 ↔ PP-01 p14, en Dark y en Light. |
| `RpLinkDownColor` Dark / Light | **Cumple**: el recurso y la paleta resuelta dan `#FF5C5C` en Dark y `#D93636` en Light. |
| Cambio de tema con el rack abierto | **Cumple**: misma instancia de página, 0 recargas y `RackCanvas.ActualTheme = Light`. Los 34 chasis se actualizan en **2,56 ms en total** (máx. 0,28 ms por chasis), cambiando solo el `.Color` de los pinceles compartidos. La captura `perf-42u-light.png` se tomó después de ese cambio. |
| 8 casos del mock | **Cumple**: `TooltipGalleryPage` muestra «8 de 8 casos cargados» en Dark y en Light. |
| Navegación completa (M2 + 10 módulos) | **Cumple**: 26 visitas, todas `[OK]`, 0 excepciones no controladas y 0 errores. El editor de rack (`dark-11`) usa la misma `ChassisFactory` y se pinta bien con el Plan B. |

## 7. Capturas reales (`docs/perf/screenshots/`, regeneradas con el Plan B)

Todas tienen 1800×1163 px y salen del `.exe` Release x64 con `PrintWindow(PW_CLIENTONLY | PW_RENDERFULLCONTENT)`, que
captura los `SpriteVisual` de `Microsoft.UI.Composition`, el `Popup` del tooltip y el WebView2.

Revisión visual del Plan B, ampliando los recortes:

- **`perf-42u-dark.png` / `perf-42u-light.png`.** Están los 1.616 puertos:
  - switches con RJ45 en 2 filas (silueta con pestaña), LED verde, rojo o gris, punto PoE ámbar, jaulas SFP+ y
    divisoria;
  - paneles pasivos sin LED, con el conector claro si está ocupado y gris si está libre, y marca ámbar en los puertos
    `Down`;
  - routers con la pantalla decorativa y su LED, y los rótulos WAN/LAN.
  
  El puerto SW-PERF-01 p3 tiene el marco de acento y su pareja PP-PERF-01 p3 también aparece resaltada. En Light, los
  mismos visuales llevan los colores claros tras cambiar de tema sin recargar.
- **`dark-02-…-hover.png` / `light-01-…-hover.png`** (RACK-CPD-01): tooltip completo de SW-Core-01 p14, colocado junto
  al puerto, y pareja PP-01 p14 resaltada.
- **`dark-03-rack-detail-24u-p101.png`** (zoom 67 %): se ven nítidos RT-P1-01 (pantalla, WAN 1–2, LAN 3–8 y SFP+ 9–10),
  SW-P1-01 (24 RJ45 con LED y PoE, 2 SFP+) y PP-P1-01 (24 conectores con números y marcas ámbar en 5, 8, 17, 18, 19 y 20).
- **Diferencia con el Plan A, a favor del Plan B:** en las capturas del Plan A, **todos** los paneles (PP-P1-01, PP-01 y
  PP-PERF-xx) se pintaban como RJ45 con LED verde o rojo, porque el render pasivo de `PatchPanelChassis` no llegaba a
  aplicarse. Con el Plan B, los paneles se pintan pasivos como pide el diseño: sin LED, con el conector según la
  ocupación y la marca ámbar en `Down`.
- **`dark-09-floor-plan-editor-utp.png`**: corregido el solape. Con `RACKPULSE_PERF=1`, las rosetas sintéticas `RP-xx-yy`
  de RACK-PERF-42U ya no se proyectan en el plano de la Planta P0 (`MockWorkspaceStore.Seed.cs`). El plano muestra las
  27 rosetas reales de demo (`R-1xx`) sin solapes y los 4 cables UTP.

| Archivo | Contenido |
|---|---|
| `dark-01-racks.png` | Lista de racks |
| `dark-02-rack-detail-42u-cpd01-hover.png` | RACK-CPD-01 (42U) con hover en SW-Core-01 p14: tooltip completo y pareja PP-01 p14 resaltada |
| `dark-03-rack-detail-24u-p101.png` | RACK-P1-01 (24U) |
| `dark-04-tooltip-gallery.png` | Galería de `PortTraceTooltip`: 8 casos |
| `dark-05-outlets.png` · `dark-06-endpoints.png` | Rosetas · Equipos finales |
| `dark-07-sites-map.png` | Locales con mapa MapLibre (WebView2) |
| `dark-08-floor-plan.png` · `dark-09-floor-plan-editor-utp.png` | Plano de planta · Editor con 4 cables UTP ortogonales en L (27 rosetas, sin `RP-*`) |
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

**M2-11b (Plan B):**

- **Nuevo:** `src/RackPulse.App/Controls/Ports/CompositionPortPalette.cs`.
- **Reescrito:** `Controls/Chassis/ChassisBase.cs`. Ahora es un `Canvas` con:
  - un host de composición y las capas de puertos;
  - `AddPort` / `AddPassivePort`;
  - `PortHitCell` y el hit-testing en `PointerMoved`, `PointerExited`, `PointerCanceled` y `PointerCaptureLost`;
  - `HitTestPort`, `TryGetPortBounds` e `InitialPalette`;
  - el refresco de tema O(1) con la métrica `chassis.theme`.
- **Modificados:**
  - `Controls/Chassis/PortHoverEventArgs.cs` (`Rect? AnchorBounds`).
  - `Controls/Chassis/ChassisFactory.cs` (paleta compartida opcional).
  - `Controls/Chassis/SwitchChassis.cs`, `PatchPanelChassis.cs` y `RouterChassis.cs`, que usan capas de composición.
  - `Controls/Ports/PortVisualFactory.cs` (`PortBrushPalette.ResolveShared`).
  - `Controls/Rack/RackCanvas.cs`:
    - el anclaje del hover se hace con `AnchorBounds`;
    - `TryGetPortBounds` es nuevo;
    - `ProbeHover` pasa por el mismo camino que el hit-testing;
    - el clic se resuelve por hit-testing y se quita `ApplyTemplate`.
  - `Controls/Rack/RackFrame.cs` (las marcas de la regla en una sola `Path`).
  - `Controls/Tooltip/PortTooltipHost.cs` (`Show(trace, anchor, Rect? localBounds)`).
  - `Views/RackDetailPage.xaml.cs` (pasa `e.AnchorBounds`).
  - `Diagnostics/AutoVerifyRunner.cs`: comprobación del hit-testing, hover con puntero real mediante `SendInput` y
    medida del cambio de tema por chasis.
  - `src/RackPulse.Mock/MockWorkspaceStore.Seed.cs` (filtro de las rosetas `RP-` en el plano).
  - `docs/adr/ADR-002-render-y-hover.md` (nota de estado en §7).
  - Este informe, el JSON, los CSV, el registro y las 28 capturas.
- `PortVisualFactory.Create` y `PortVisualState` (puertos XAML del Plan A) se conservan sin uso en el rack: siguen
  aportando `GetFootprint` y las constantes de medida que usan los chasis.
- Sin SQLite ni EF Core. Sin commits.

**M2-11 (Plan A, revisión anterior):** `Diagnostics/PerfReport.cs`, `PerfSweepButton.cs` y `AutoVerifyRunner.cs`;
`App.xaml.cs`; `Services/IThemeService.cs`, `ThemeService.cs` y `ViewModels/ShellViewModel.cs`;
`Views/RackDetailPage.xaml.cs`; `Controls/Rack/RackCanvas.cs`; `Controls/Tooltip/PortTraceTooltip.xaml(.cs)` y
`PortTooltipHost.cs` (ver §3.1).

## 9. Pendiente

1. Barrido manual con ratón físico, 60 s a zoom 1 y 0,5 (§9, paso 3), durante GATE-01. La entrada real automatizada
   con `SendInput` (§6) ya cubre el camino `PointerMoved` → hit-testing → tooltip.
2. Decidir sobre el tooltip interactivo (`IsHitTestVisible = false` frente a ADR-002 §5).
3. Opcional: si se quiere bajar `rack.open.wall` de ≈ 0,7 s, la siguiente palanca son los 1.616 `TextBlock` de
   números (§4.3). Habría que aceptar que se vean borrosos a zoom alto o rasterizarlos a varias escalas.
4. `TooltipGalleryPage` sigue cortando la 4.ª columna a 1440 px lógicos (observación menor, fuera de alcance).
5. Migrar los campos `[ObservableProperty]` a propiedades parciales (`MVVMTK0045`), sin urgencia.
