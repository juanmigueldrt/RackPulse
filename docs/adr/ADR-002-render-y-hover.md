# ADR-002: Renderizado de rack, hover < 16 ms y reparto de archivos de M2

- **Estado:** Aceptado
- **Fecha:** 2026-11-28
- **Issue:** ORC-163 (M2-01)
- **Relacionado:** ADR-001 (arquitectura UI-first), GATE-00 (diseño aprobado `RackPulse.figcraft`), GATE-01 (entrada de SQLite)

## Contexto

M2 entrega el detalle de rack (`D07`–`D10` / `L07`–`L10`): un frontal de hasta 42U con switches, paneles de parcheo y routers. Al pasar el puntero por un puerto se resalta ese puerto, se resalta su pareja en el panel de parcheo y aparece la traza física (`PortTraceTooltip`, catálogo en `03-porttracetooltip-catalogo.png`).

Hay dos objetivos medibles:

- **Hover < 16 ms** (un fotograma a 60 Hz) desde el evento de puntero hasta el fotograma con el resaltado y el tooltip.
- **Carga < 500 ms** de un rack denso de 42U con más de 1.500 puertos.

Con más de 1.500 puertos, cualquier coste por puerto se multiplica: un `UserControl`, un `ToolTip`, un `VisualStateManager` o un binding por puerto basta para no cumplir ninguno de los dos objetivos.

Además, GATE-00 aprobó 64 pantallas (32 Dark `D01`–`D32` + 32 Light `L01`–`L32`). Esas pantallas añaden 10 módulos nuevos a la Fase 1 (`ORC-186`–`ORC-191`). Varios agentes van a trabajar en paralelo en ellos, así que este ADR fija también quién es dueño de cada archivo.

Estado del código al redactar este ADR:

- `PortDto` ya trae `Row` y `Column` (rejilla del frontal), `State` y `PoE`.
- `IPortTraceTooltipService.GetTracesForRackAsync(RackId)` ya devuelve `IReadOnlyDictionary<PortId, PortTraceDto>`.
- `PortTraceDto` **no** trae todavía el puerto emparejado del panel. Se añade en el bloque de contratos C1 (§11.1).
- `UniFiTheme.xaml` no tiene todavía `RpLinkDownColor`. En `RackPulse.variables.json` figura como `Color/RpLinkDownColor (PROPUESTO)`, con Dark `#FF5C5C` y Light `#D93636`.

## Decisión

### 1. Un solo tooltip para todo el rack

- Hay **un único `Popup`** por rack. Lo crea y lo gestiona `PortTooltipHost`, y `RackCanvas` es su único propietario (una instancia por `RackCanvas`).
- **Prohibido** `ToolTipService.ToolTip`, `ToolTip` o `TeachingTip` en un puerto o en un chasis. Prohibido también crear un `Popup` por puerto.
- El contenido del `Popup` es **una sola** instancia de `PortTraceTooltip` que se reutiliza: en cada hover solo se cambian sus propiedades. No se crea ni se destruye el control.
- `PortTraceTooltip` tiene preparadas 4 filas de salto (`RackDevice → PatchPanel → WallOutlet → Endpoint`) y una banda de aviso. Al pasar a otro puerto solo cambian `Text` y `Visibility`. No usa `ItemsControl` ni plantillas.
- El `Popup` **no** cuelga del contenido que hace zoom. Se abre sin padre visual (`XamlRoot = rackCanvas.XamlRoot`) y se coloca en coordenadas de ventana. Para calcularlas se transforma el rectángulo del puerto con `port.TransformToVisual(null)`. Así el tooltip conserva su tamaño y su nitidez con cualquier `ZoomFactor`.
- Propiedades del `Popup`: `IsLightDismissEnabled = false`, `ShouldConstrainToRootBounds = true`. Si no cabe a la derecha del puerto, se abre a la izquierda; si no cabe debajo, se abre encima. Se separa 8 px (`RpSpacingS`) del puerto.
- Un `Popup` sin padre no hereda el tema. Por eso `PortTooltipHost` copia `rackCanvas.ActualTheme` en `PortTraceTooltip.RequestedTheme` al abrirlo y cada vez que salta `ActualThemeChanged`.

### 2. Puertos ligeros creados en código

- Cada puerto es un `FrameworkElement` mínimo creado en C# por `PortVisualFactory` (`Controls/Ports/PortVisualFactory.cs`).
  - La raíz es un `Border` cuyo `Tag` guarda el `PortId`, sin envolver (`port.Tag is PortId id`). Se lee con `PortVisualFactory.TryGetPortId`.
  - Dentro lleva primitivas (`Rectangle`, `Path`, `Ellipse`, `TextBlock`): contorno, jaula, LED, punto PoE y número.
- **Presupuesto por puerto:** como mucho **6 elementos** (raíz + 5 hijos). Solo la raíz responde al puntero (`IsHitTestVisible = true`); los hijos llevan `IsHitTestVisible = false`.
- **Sin** `UserControl`, **sin** XAML por puerto, **sin** `{Binding}` ni `{x:Bind}`, **sin** `VisualStateManager` y **sin** lambdas por puerto. `ChassisBase` suscribe **un único método compartido** (`OnPortPointerEntered`/`OnPortPointerExited`) en la raíz de cada puerto y lo traduce a sus eventos `PortHoverStarted`/`PortHoverEnded` (`PortHoverEventArgs(PortId, Anchor)`). `RackCanvas` se suscribe una vez por chasis, no por puerto.
- **Primera medida si M2-11 no cumple (antes del Plan B):** quitar el `TextBlock` del número de puerto. En su lugar, el chasis pinta una etiqueta por grupo (por ejemplo `1–24`) y el número se ve en el tooltip y en el panel lateral. Así se pasa de 6 a 5 elementos por puerto y se eliminan unas 1.600 mediciones de texto en la carga.
- `PortVisualState.Apply(port, state, highlighted, palette)` es el **único** punto que asigna pinceles a un puerto:

| Estado / señal | Cuerpo / LED | Contorno |
|---|---|---|
| `PortLinkState.Up` (Conectado) | `RpLinkUpBrush` | `RpBorderBrush` |
| `PortLinkState.Down` (**Incompleto**, ORC-271) | marca ámbar `RpPoeBrush`, sin LED rojo | `RpBorderBrush` con opacidad 0,5 |
| `PortLinkState.Planned` (ORC-271) | sin LED | `DsFillSystemAttentionBrush` |
| `PortLinkState.Faulty` (**Averiado** anotado, ORC-271) | `RpLinkDownBrush` | `RpLinkDownBrush` |
| `PortLinkState.Free` | `RpPortFreeBrush` | `RpBorderBrush` |
| `PortLinkState.Disabled` | `RpSurfaceBrush` y opacidad 0,4 en la raíz | `RpBorderBrush` |
| `PoE = true` (se suma al estado) | punto `RpPoeBrush` | según estado |
| Puerto bajo el cursor | `RpAccentBrush` | `RpOnAccentBrush` |
| Puerto emparejado | según estado | `RpAccentBrush` |

- **Pinceles cacheados por chasis.** Cada `ChassisBase` resuelve **una vez** una `PortBrushPalette` (`PortBrushPalette.Resolve(this)`) con los `Rp*Brush` del tema activo, y todos los puertos del chasis comparten esas instancias. No se busca ningún recurso por puerto.
- **Cambio de tema.** En `ActualThemeChanged`, `ChassisBase` vuelve a resolver la paleta y la aplica con los *theme appliers* registrados (`RegisterThemeApplier`) y con `PortVisualState.Apply` sobre sus puertos. Ese coste `O(puertos del chasis)` solo se paga al cambiar de tema, nunca durante el hover. No se reconstruye el árbol.
- **Token nuevo `RpLinkDown`.** Lo añade ORC-164 a `Themes/UniFiTheme.xaml`, en los tres `ThemeDictionaries`:

| Clave | `Default` (Dark) | `Light` | `HighContrast` |
|---|---|---|---|
| `RpLinkDownColor` | `#FF5C5C` | `#D93636` | sin `Color` propio |
| `RpLinkDownBrush` | `SolidColorBrush` → `RpLinkDownColor` | ídem | `SolidColorBrush` → `SystemColorWindowTextColor` |

  **ORC-271:** `PortLinkState` es estado *documentado* (derivado del cableado, salvo `Disabled`), no telemetría: `Down` se muestra como «Incompleto» (ámbar `RpPoeBrush`) y `RpLinkDownBrush` queda reservado al cable averiado (`Faulty`). Precedencia: `Faulty` > `Planned` > `Down` > `Up`. Texto original de este ADR: se usa en puertos `Down` y en la banda de aviso de `PortTraceTooltip` cuando `Completeness != Complete && Completeness != Free`. Con esto, `RackPulse.variables.json` y el XAML quedan alineados en 15 colores. La marca `(PROPUESTO)` del archivo de diseño se retira en la siguiente exportación de diseño, que no forma parte de este ADR.

### 3. Trazas precalculadas, hover en `O(1)`

- `RackDetailViewModel` lanza en paralelo las dos llamadas al cargar el rack (`Task.WhenAll`):
  - `IRackQueryService.GetRackAsync(rackId)`
  - `IPortTraceTooltipService.GetTracesForRackAsync(rackId)`. Se llama **una sola vez** por apertura del rack.
- El resultado se guarda tal cual en `IReadOnlyDictionary<PortId, PortTraceDto> Traces` y se entrega a `RackCanvas`.
- Durante el hover **no** se llama a ningún servicio, no hay `await` y no se reserva memoria. El hover hace un `TryGetValue(portId, out var trace)` y pinta.
- `GetTraceAsync(PortId)` queda para casos fuera del rack, como Recursos → Puertos. `RackCanvas` nunca lo usa.
- Si falta un `PortId` en el diccionario, se muestra el tooltip con `Completeness = Free` y se registra un aviso en `Debug`. Que falte es un fallo del mock, no del hover.

### 4. Resaltado inmediato sin tocar el árbol visual

- `RackCanvas` mantiene un índice `Dictionary<PortId, ChassisBase>` que se rellena al construir los chasis. Cada chasis guarda su propio `PortId → visual` (`GetPortVisual`).
- El hover llama como mucho 4 veces a `ChassisBase.SetPortHighlight(id, on)`:
  1. Quita el resaltado del puerto anterior y de su pareja.
  2. Pone el resaltado en el puerto nuevo.
  3. Si `trace.PatchPanelPortId` o `trace.PatchedDevicePortId` no es nulo y ese puerto está en este rack, le pone el resaltado de pareja.
- Cada llamada solo cambia `Brush` u `Opacity` de los hijos ya existentes, mediante `PortVisualState.Apply`.
- No se añaden, quitan ni reordenan hijos. No se cambian `Width`, `Height`, `Margin`, `Padding` ni `StrokeThickness`, así que no hay pase de layout. No hay animaciones.

### 5. Detección de hover y antiparpadeo

- El hit-testing lo hace el framework sobre la raíz de cada puerto. `ChassisBase` lo convierte en `PortHoverStarted`/`PortHoverEnded` (§2).
- `RackCanvas` atiende esos dos eventos de cada chasis con **un único par de manejadores**, más su propio `PointerExited` para cuando el puntero sale del lienzo.
- Todo lo que no es puerto (rótulos, raíles, fondos de chasis, etiquetas, hijos del puerto) lleva `IsHitTestVisible = false`.
- Si el `PortId` recibido es igual al último, el manejador sale sin hacer nada.
- **Apertura con 0 ms de retardo.** El tooltip se abre o se actualiza en el mismo evento de puntero. No hay temporizador de apertura.
- **Cierre diferido 80 ms.** Al salir de un puerto (`PortHoverEnded`: al hueco, al fondo o fuera del canvas), `PortTooltipHost.RequestClose()` arranca un único `DispatcherQueueTimer` (`Interval = 80 ms`, `IsRepeating = false`). El temporizador se crea una vez, con `DispatcherQueue.CreateTimer()`.
  - Si el puntero entra en otro puerto antes de los 80 ms, `Show(...)` llama a `CancelClose()` y reutiliza el `Popup` abierto. Solo se mueve y se cambia el contenido, sin cerrar ni volver a abrir.
  - Si el puntero entra en el propio tooltip (`PointerEntered` del contenido), se cancela el cierre. Esto permite seleccionar texto o pulsar «Ver traza completa». Al salir del tooltip (`PointerExited`), vuelve a arrancar el cierre de 80 ms.
  - Si vence el temporizador, se cierra el `Popup` y se restauran los resaltados.
- Con el cierre diferido, el tooltip no parpadea al cruzar los 2 px de hueco entre puertos contiguos.

### 6. Escala y zoom

**Escala fija del lienzo (a `ZoomFactor = 1`):**

| Medida | Valor |
|---|---|
| 1U | **44 px** de alto |
| Ancho frontal 19" (raíles incluidos) | **880 px** |
| Raíl lateral / orejeta (`EarWidth`) | 20 px cada lado |
| Cuerpo del chasis entre orejetas | 840 px |
| Margen interior del frontal (`FaceplatePadding`) | 10 px |
| Columna de rótulo del equipo (`LabelColumnWidth`) | 160 px |
| Insignia de tipo (`BadgeWidth`) | 72 px |
| Rack de 42U | 880 × 1.848 px (+ 24 px de cabecera y pie) |
| Cuerpo RJ-45 (`PortVisualFactory.Rj45Width`) | 22 px de ancho; el resto del tamaño lo da `PortVisualFactory.GetFootprint(PortMedium)` |
| Zona de puertos (`ChassisBase.GetPortArea`) | de `20 + 10 + 160 = 190 px` hasta `880 − 20 − 10 − (72 + 10) = 768 px`, es decir, 578 px para 2 filas × 24 RJ-45 más el bloque SFP+ |

- La escala es **esquemática y no isótropa**. A 44 px/U, unos 19" reales medirían unos 478 px. Se estira el ancho a 880 px para que 48 puertos y 4 SFP+ quepan en una fila legible, como en `D07`/`D08`. Las alturas en U sí son exactas.
- Las constantes tienen una sola fuente:
  - Medidas de rack y chasis: `ChassisBase.RackUnitHeight = 44`, `ChassisBase.ChassisWidth = 880`, `EarWidth`, `FaceplatePadding`, `LabelColumnWidth` y `BadgeWidth`.
  - Medidas de puerto: `PortVisualFactory.Rj45Width` y `GetFootprint`.
  - Ningún otro archivo escribe estos números: `RackCanvas` y las páginas usan las constantes.
- Posición vertical de un equipo (U numeradas de abajo arriba, `PositionU` = U más baja): `top = HeaderPx + (rack.HeightU - (device.PositionU + device.HeightU - 1)) * 44`.
- La posición de cada puerto dentro del chasis sale de `PortDto.Row` y `PortDto.Column`, multiplicados por el paso de celda y con el origen de la rejilla que fija cada chasis. Todas las coordenadas a zoom 1 son enteras y `UseLayoutRounding = true`, para que los bordes de 1 px queden nítidos.

**Zoom: `ScrollViewer` con `ZoomMode="Enabled"`. Se descarta `Viewbox`.**

| Criterio | `ScrollViewer` + `ChangeView` | `Viewbox` |
|---|---|---|
| Coste por paso de zoom | El compositor aplica la escala (DirectManipulation). No hay Measure/Arrange. | Cambiar el tamaño de `Viewbox` vuelve a medir y colocar todo el árbol: más de 1.500 elementos en cada paso. |
| Nitidez | El contenido vectorial se vuelve a rasterizar a la escala final al terminar la manipulación. | Nítido en reposo, pero la escala depende del tamaño del contenedor, no del usuario. |
| Zoom del usuario (rueda, pellizco, botones) | Nativo: `ChangeView(h, v, zoom)`, con `MinZoomFactor`/`MaxZoomFactor`. | Hay que envolverlo en otro `ScrollViewer` y transformar a mano. |
| Coordenadas para hit-testing | `GetCurrentPoint(rackCanvas)` ya devuelve coordenadas del lienzo, sin zoom. Sirve tal cual para el Plan B. | Igual, pero a costa de un relayout en cada paso. |
| Posición del `Popup` | `TransformToVisual(null)` incluye la escala del zoom. | Igual. |

Configuración que fija ORC-171 en `RackDetailPage`:

- `ZoomMode="Enabled"`, `MinZoomFactor="0.25"`, `MaxZoomFactor="4"`, `HorizontalScrollBarVisibility="Auto"`, `VerticalScrollBarVisibility="Auto"`.
- Al abrir el rack, «Ajustar a alto»: `zoom = clamp(viewportHeight / canvasHeight, 0.25, 1)` y `ChangeView(null, 0, zoom, disableAnimation: true)`.
- Botones `−` / `+` (pasos ×1,25) y «100 %» con `ChangeView(..., disableAnimation: false)`.
- Mientras se hace zoom o desplazamiento (`ViewChanging` con `IsInertial` o una manipulación en curso), `RackCanvas.SuspendHover()` cierra el tooltip y no abre ninguno nuevo. En `ViewChanged` con `IsIntermediate = false`, se reanuda.

### 7. Plan B: un elemento por chasis con hit-testing matemático

**Cuándo se activa.** Si M2-11 (§9) mide cualquiera de estos resultados en Release x64, en Dark o en Light:

- latencia de hover **p95 > 16 ms** por evento, o
- carga inicial **> 500 ms** en el rack de 42U con más de 1.500 puertos.

En ese caso, el orquestador abre un issue «M2-11b Plan B» y reasigna los chasis.

> **Estado (2026-11-28, M2-11b / ORC-173): Plan B activo.** M2-11 midió `rack.load` ≈ 1,1–1,35 s con el Plan A.
> Implementación: `ChassisBase` hereda de `Canvas` (sin plantilla ni `XamlReader`) y aloja un único host de composición.
> Los puertos son `SpriteVisual` agrupados en capas (`CreatePortLayer`) con pinceles compartidos (`CompositionPortPalette`).
> Los números de puerto siguen siendo `TextBlock` XAML, en una capa por encima de los sprites.
> El hit-testing recorre ≤ 52 celdas por chasis, y `PortHoverEventArgs.AnchorBounds` se pasa a `PortTooltipHost.Show(trace, anchor, localBounds)`.
> Resultado en Release x64: `rack.load` ≤ 388 ms y `hover.frame` p95 ≈ 14,7 ms en ambos temas (ver `docs/perf/M2-11-medicion.md`).

**Qué cambia:**

- Cada chasis pasa a ser **un solo** `FrameworkElement` (`ChassisSurface`, derivado de `Grid`) que dibuja todos sus puertos en capa de composición. Usa `ElementCompositionPreview.SetElementChildVisual` con un `ContainerVisual` y un `SpriteVisual` por puerto. Los `CompositionColorBrush` equivalentes a la `PortBrushPalette` se comparten entre puertos del mismo chasis.
- El árbol XAML pasa de unos 10.000 elementos (1.616 puertos × hasta 6 elementos + decoración) a unos 40 en un rack de 42U.
- **Hit-testing matemático** en el `PointerMoved` del chasis, con `p = e.GetCurrentPoint(chassis).Position`:

  ```
  col = floor((p.X - gridOriginX) / pitchX)
  row = floor((p.Y - gridOriginY) / pitchY)
  dentro = (p.X - gridOriginX) - col * pitchX < cellW
        && (p.Y - gridOriginY) - row * pitchY < cellH   // excluye el hueco
  portId = dentro ? grid[row, col] : null              // PortId?[,] precalculado
  ```

  Los grupos con otro paso (SFP+) son un segundo bloque de rejilla con su propio origen. Coste: `O(1)` por evento.
- El resaltado cambia `SpriteVisual.Brush` al pincel de hover o al de pareja.
- No cambian `PortTooltipHost`, `PortTraceTooltip`, el diccionario de trazas, el antiparpadeo ni `RackDetailPage`. El Plan B solo sustituye `PortVisualFactory` y el interior de los chasis.

Para que el cambio sea barato, `RackCanvas` y `PortTooltipHost` solo usan la API pública de `ChassisBase`:

- los eventos `PortHoverStarted` y `PortHoverEnded`;
- `SetPortHighlight` y `ClearPortHighlights`;
- `SetPortState`;
- `PortHoverEventArgs.Anchor`, para colocar el tooltip.

En el Plan B, `ChassisBase` sigue lanzando esos mismos eventos desde su hit-testing matemático. `PortHoverEventArgs` gana un `Rect AnchorBounds` opcional con los límites de la celda, porque ya no hay un elemento por puerto que sirva de ancla.

### 8. Jerarquía visual

```
RackDetailPage                                  (Views/RackDetailPage.xaml · ORC-171)
└── Grid  [cabecera · lienzo · panel lateral]
    └── ScrollViewer  ZoomMode="Enabled"  Min 0.25 · Max 4   (ChangeView)
        └── RackCanvas : Canvas                 (Controls/Rack/RackCanvas.cs · ORC-166)
            │   un par de manejadores PortHoverStarted/Ended por chasis + PointerExited
            │   Dictionary<PortId, ChassisBase> · IReadOnlyDictionary<PortId, PortTraceDto>
            │
            ├── ─ ─ PortTooltipHost  (propiedad, no hijo visual)  (Controls/Tooltip · ORC-172)
            │         └── Popup  (único, sin padre visual, XamlRoot del canvas)
            │               └── PortTraceTooltip  (única instancia reutilizada · ORC-170)
            │
            ├── RackFrame  (raíles + regla de U; IsHitTestVisible=false)
            │
            └── ChassisBase : Control ×N  (Canvas.Top = f(PositionU))   (Controls/Chassis · ORC-164)
                │   880 × HeightU·44 px · PortBrushPalette cacheada · ActualThemeChanged
                ├── SwitchChassis      (ORC-167)
                ├── PatchPanelChassis  (ORC-168)
                ├── RouterChassis      (ORC-169)
                └── GenericChassis     (respaldo interno de ChassisFactory · ORC-164)
                    └── PART_Surface : Canvas
                        ├── marco / orejetas / rótulo / insignia   (IsHitTestVisible=false)
                        └── puertos ligeros: Border  (Canvas.Left/Top enteros)
                              Tag = PortId · pinceles de PortBrushPalette
                              └── Rectangle/Path/Ellipse/TextBlock  (≤ 5, IsHitTestVisible=false)
                              (sin UserControl, sin binding, sin VSM)

Plan B (§7): ChassisBase ── ChassisSurface (1 elemento) ── ContainerVisual ── SpriteVisual × puertos
```

Para decoración, los chasis pueden usar `Canvas`, `Grid`, `Path` o `Ellipse`, siempre con `IsHitTestVisible=false` y sin superar **8 elementos de decoración por U**. El único elemento que responde al puntero es el puerto.

### 9. Protocolo de medición (M2-11 · ORC-173)

**Instrumentación.** ORC-166 crea `Diagnostics/PerfProbe.cs`: una clase estática con `Stopwatch.GetTimestamp()` y un búfer circular de 4.096 muestras. No hace nada salvo que la variable de entorno `RACKPULSE_PERF=1` esté definida al arrancar. API fija:

```csharp
PerfProbe.Mark(string name);                        // marca de tiempo con nombre
PerfProbe.Begin(string metric) -> long ts;          // inicio
PerfProbe.End(string metric, long ts);              // muestra = elapsed ms
PerfProbe.EndOnNextFrame(string metric, long ts);   // cierra en el siguiente CompositionTarget.Rendering
```

**Escenario.** Rack mock `RACK-PERF-42U` (bloque C1):

- 42U: 16 switches de 48 RJ-45 + 4 SFP+, 16 paneles de 48 puertos, 2 routers de 1U con 8 puertos y 8U libres.
- 1.616 puertos en total, de los que el 70 % tienen traza completa y el resto las variantes `MissingPatchCord`, `NoWallOutlet`, `NoEndpoint` y `Free`.
- Build Release x64 sin depurador adjunto (`dotnet build -c Release -p:Platform=x64`, ejecutando el `.exe`). Ventana a 1920×1080 y escala de pantalla 100 %.

**Métricas y puntos de medida:**

| Métrica | Inicio (`Begin`) | Fin | Objetivo |
|---|---|---|---|
| `rack.load` | `RackDetailPage.OnNavigatedTo` (ORC-171) | `EndOnNextFrame` tras `RackCanvas.Loaded`, con todos los chasis creados (ORC-166) | **< 500 ms** |
| `rack.load.data` | idem | fin del `Task.WhenAll` de §3 (ORC-165) | informativo |
| `rack.load.build` | inicio de la construcción de chasis | fin (ORC-166) | informativo |
| `hover.handler` | entrada del manejador de `PortHoverStarted` en `RackCanvas` cuando cambia de puerto | salida del manejador | informativo |
| `hover.frame` | idem | `EndOnNextFrame` (resaltado y tooltip ya presentados) | **p95 < 16 ms** |

**Procedimiento (lo ejecuta ORC-173):**

1. **Carga:** 1 arranque en frío y 10 aperturas en caliente del rack (ir a la lista y volver). Se informa de la del arranque en frío y de p50/max de las aperturas en caliente. Cumple si **todas** las aperturas en caliente y la del arranque en frío son < 500 ms.
2. **Hover automático:** botón oculto «Barrido de hover», visible solo con `RACKPULSE_PERF=1` y propiedad de ORC-173. Llama a `RackCanvas.ProbeHover(PortId)` para cada puerto del rack, en orden de rejilla y luego en orden aleatorio con semilla fija 42. Espera un `CompositionTarget.Rendering` entre puertos. `ProbeHover` ejecuta el mismo camino que el manejador de `PortHoverStarted`. Son más de 3.200 muestras de `hover.frame`.
3. **Hover manual:** 60 s de barrido real con ratón, en zigzag por todo el rack a zoom 1 y a zoom 0,5. Mide el camino completo, incluido el hit-testing del framework.
4. Los pasos 1–3 se repiten en **Dark** y en **Light** (cambio por `IThemeService`). En una de las dos pasadas se cambia de tema con el rack abierto, para comprobar que los pinceles se actualizan sin recargar.
5. Se calculan p50, p95 y max por métrica (`Diagnostics/PerfReport.cs`, ORC-173) y se exportan a CSV en `%LOCALAPPDATA%\RackPulse\perf\`. Es un archivo de diagnóstico, no persistencia de datos.
6. Informe en `docs/perf/M2-11-medicion.md`: una tabla por tema, hardware (CPU, GPU, RAM, resolución, Hz) y la conclusión «Plan A se mantiene» o «activar Plan B» según el umbral de §7.

**Comprobaciones funcionales en la misma sesión:**

- Hay un único `Popup` abierto. Se verifica recorriendo `VisualTreeHelper.GetOpenPopupsForXamlRoot`.
- Barriendo puertos contiguos, el tooltip no parpadea.
- El tooltip no se cierra al entrar en él.
- La pareja del panel se resalta.
- Los colores `RpLinkDown` coinciden con `#FF5C5C` (Dark) y `#D93636` (Light).

### 10. Normas comunes de la Fase 1 UI

- **Solo datos mock en memoria.** Hasta GATE-01 están prohibidos SQLite, EF Core, migraciones, repositorios y cualquier persistencia, igual que en ADR-001. Importar y exportar en Configuración (`ORC-191`) serializa a JSON el estado en memoria del mock, a un archivo que elige el usuario. No es una base de datos y no se relee al arrancar.
- **Pagos (`ORC-191`)** es una maqueta. No hay pasarela, no se envía nada a terceros y no hay campos que capturen ni guarden números de tarjeta reales. La ficha de cliente (`D31`) muestra datos ficticios del seed.
- **Mapa (`ORC-186`)** solo con proveedores libres, como fija `D28`: MapLibre GL JS (vector) u OpenStreetMap (teselas raster) dentro de `WebView2`. WebView2 viene con Windows App SDK, así que no hace falta paquete nuevo. Mapbox no está soportado.
  - Atribución visible `© OpenStreetMap contributors`.
  - Hay que respetar la política de uso de teselas de OSM: caché del navegador y nada de descargas masivas.
  - La comunicación C# ↔ JS va por `CoreWebView2.PostWebMessageAsJson` y `WebMessageReceived`. No se usan `AddHostObjectToScript` ni `ExecuteScriptAsync` en el hover.
  - La versión de MapLibre GL JS queda fijada con versión exacta en `maplibre-host.html`.
  - Si los recursos de `Assets/Map/` necesitan una entrada de contenido en el `.csproj`, se pide al orquestador (ADR-001 §8).
- **Tokens:** ningún archivo fuera de `UniFiTheme.xaml` define colores hex. Los módulos usan `{ThemeResource Rp*}`. Si a un módulo le falta un token, lo pide al orquestador, que lo añade en bloque.
- **Controles de M2:** los módulos pueden usar `RackCanvas`, `ChassisBase` y los demás controles de M2 tal como están, pero no editarlos. Si necesitan un cambio, lo piden.
- **Esqueletos:** un archivo creado como esqueleto en un bloque del orquestador pasa a ser **propiedad exclusiva** del issue que figura junto a él en §11.

### 11. Reparto de archivos sin solapamiento

Rutas relativas a `src/`. Lo que está fuera de `RackPulse.App` se indica con el proyecto. Ningún archivo tiene dos dueños.

#### 11.1 Bloque C1: contratos de M2 (orquestador, antes de la ola 1)

Los contratos solo los cambia el orquestador (ADR-001 §8).

| Archivo | Cambio |
|---|---|
| `RackPulse.Contracts/Dtos/TraceDtos.cs` | `PortTraceDto` añade dos parámetros al final: `PortId? PatchPanelPortId = null` (puerto de panel unido por latiguillo, si el origen es switch o router) y `PortId? PatchedDevicePortId = null` (puerto de switch o router, si el origen es un panel). Los parámetros por defecto no rompen a los llamadores actuales. |
| `RackPulse.Mock/MockTraceResolver.cs` | Rellena `PatchPanelPortId` y `PatchedDevicePortId`. |
| `RackPulse.Mock/MockDataSeed.cs` | Añade `RACK-PERF-42U` (§9) y mantiene los dos racks existentes. |

#### 11.2 M2 original (detalle de rack)

| Issue | ID | Ola | Archivos propios (crea o edita) |
|---|---|---|---|
| **ORC-163** | M2-01 | 0 | `docs/adr/ADR-002-render-y-hover.md` |
| **ORC-164** | M2-03 · Base de chasis, puertos ligeros y tokens | 1 | `RackPulse.App/Controls/Chassis/ChassisBase.cs` (incluye las constantes de §6) · `Controls/Chassis/ChassisFactory.cs` (`DeviceKind` → chasis, más el `GenericChassis` de respaldo) · `Controls/Chassis/PortHoverEventArgs.cs` · `Controls/Ports/PortVisualFactory.cs` (incluye `PortBrushPalette`) · `Controls/Ports/PortVisualState.cs` · esqueletos `Controls/Chassis/SwitchChassis.cs`, `PatchPanelChassis.cs`, `RouterChassis.cs`, que pasan a ORC-167/168/169 · **edición** de `Themes/UniFiTheme.xaml` (solo `RpLinkDownColor`/`RpLinkDownBrush` en los 3 diccionarios) |
| **ORC-170** | M2-07 · `PortTraceTooltip` | 1 | `Controls/Tooltip/PortTraceTooltip.xaml` · `Controls/Tooltip/PortTraceTooltip.xaml.cs` (un `UserControl` permitido: hay una sola instancia) |
| **ORC-165** | M2-10 · `RackDetailViewModel` | 1 | `ViewModels/RackDetailViewModel.cs` · **edición** de `App.xaml.cs`: una línea `AddTransient<RackDetailViewModel>()` |
| **ORC-166** | M2-02 · `RackCanvas` | 2 | `Controls/Rack/RackCanvas.cs` · `Controls/Rack/RackFrame.cs` · `Diagnostics/PerfProbe.cs` |
| **ORC-167** | M2-04 · `SwitchChassis` | 2 | `Controls/Chassis/SwitchChassis.cs` |
| **ORC-168** | M2-05 · `PatchPanelChassis` | 2 | `Controls/Chassis/PatchPanelChassis.cs` |
| **ORC-169** | M2-06 · `RouterChassis` | 2 | `Controls/Chassis/RouterChassis.cs` |
| **ORC-172** | M2-08 · `PortTooltipHost` | 2 | `Controls/Tooltip/PortTooltipHost.cs` (`Popup`, posicionamiento, `DispatcherQueueTimer` 80 ms, sincronización de tema) |
| **ORC-171** | M2-09 · `RackDetailPage` | 3 | `Views/RackDetailPage.xaml` · `Views/RackDetailPage.xaml.cs` · **edición** de `Services/NavigationService.cs` (descomentar la línea `RackDetail`) · **edición** de `Views/RacksPage.xaml(.cs)` y `ViewModels/RacksViewModel.cs` (solo el comando «Abrir rack») |
| **ORC-173** | M2-11 · Verificación | 4 | `Diagnostics/PerfReport.cs` · `Diagnostics/PerfSweepButton.cs` (solo con `RACKPULSE_PERF=1`; lo inserta `RackDetailPage` mediante un `ContentPresenter` vacío que reserva ORC-171) · `docs/perf/M2-11-medicion.md` |

**API fija entre issues de M2.** Se publica aquí para que las olas 1 y 2 compilen juntas:

```csharp
// ORC-164 (namespace RackPulse.App.Controls.Chassis / .Ports)
public abstract partial class ChassisBase : Control {
    public const double RackUnitHeight = 44, ChassisWidth = 880, EarWidth = 20; // + FaceplatePadding, LabelColumnWidth, BadgeWidth
    public RackDeviceDto? Device { get; set; }                       // DependencyProperty
    public event EventHandler<PortHoverEventArgs>? PortHoverStarted;
    public event EventHandler<PortHoverEventArgs>? PortHoverEnded;
    public static double GetHeightForUnits(int heightU);
    public FrameworkElement? GetPortVisual(PortId id);
    public void SetPortHighlight(PortId id, bool on);
    public void ClearPortHighlights();
    public void SetPortState(PortId id, PortLinkState state);
    protected PortBrushPalette Palette { get; }
    protected abstract void BuildFaceplate(Canvas surface, RackDeviceDto device); // cada chasis
    protected FrameworkElement AddPort(Canvas surface, PortDto port, double left, double top, bool labelAbove);
    protected void RegisterThemeApplier(Action<PortBrushPalette> apply);
}
public sealed record PortHoverEventArgs(PortId PortId, FrameworkElement Anchor);
public static class ChassisFactory { public static ChassisBase Create(RackDeviceDto device); }
public sealed class PortBrushPalette { public static PortBrushPalette Resolve(FrameworkElement scope); /* LinkUp, LinkDown, PortFree, Poe, Accent… */ }
public static class PortVisualState { public static void Apply(FrameworkElement port, PortLinkState state, bool highlighted, PortBrushPalette? palette = null); }
// ORC-166
public sealed class RackCanvas : Canvas {
    public void Load(RackDetailDto rack, IReadOnlyDictionary<PortId, PortTraceDto> traces);
    public event EventHandler<PortId>? PortSelected;              // clic
    public void SuspendHover(); public void ResumeHover();
    internal void ProbeHover(PortId id);                          // solo PerfProbe
}
// ORC-172
public sealed class PortTooltipHost {
    public PortTooltipHost(FrameworkElement owner);
    public void Show(PortTraceDto trace, Rect portBoundsInWindow);
    public void RequestClose(); public void CancelClose(); public void CloseNow();
}
// ORC-170
public sealed partial class PortTraceTooltip : UserControl {
    public void SetTrace(PortTraceDto trace);                     // sin bindings, asignación directa
}
```

Olas: **0** ADR y C1 → **1** ORC-164, ORC-170, ORC-165 → **2** ORC-166, ORC-167, ORC-168, ORC-169, ORC-172 → **3** ORC-171 → **4** ORC-173. Dentro de una ola, los issues no comparten archivos.

#### 11.3 Bloque C2: contratos, mock y esqueletos de los 10 módulos (orquestador, después de M2 y antes de ORC-186–191)

Este bloque amplía ADR-001 §2: además de `IRackQueryService` e `IPortTraceTooltipService`, la UI conoce las interfaces de esta lista. `IMockNetworkDataService` no cambia.

**Identificadores** (`RackPulse.Contracts/Ids.cs`, `readonly record struct X(Guid Value)`): `SiteId`, `FloorId`, `RoomId`, `CableRunId`, `NetworkId`, `WlanId`, `DeviceTemplateId`, `ProjectId`, `UserId`, `RoleId`, `ActivityEntryId`, `CustomerId`, `SubscriptionId`, `InvoiceId`.

**Enumeraciones** (`RackPulse.Contracts/Enums.cs`): `RackFace { Front, Back }` · `CableBendOrder { HorizontalFirst, VerticalFirst }` · `NetworkKind { Lan, Vlan }` · `WlanSecurity { Open, Wpa2Personal, Wpa3Personal, Wpa2Enterprise }` · `WlanBand { Ghz24, Ghz5, Ghz6, Dual }` · `ResourceTab { Sites, Floors, Rooms, Devices, Ports, Connections }` · `ActivitySeverity { Info, Warning, Error }` · `ActivityCategory { Rack, Cable, Network, User, Settings, Billing }` · `UserRole { Owner, Admin, Technician, Viewer }` · `Permission` (`[Flags]`: `View, EditRacks, EditCabling, EditNetworks, ManageUsers, ManageBilling, ImportExport`) · `SubscriptionPlan { Basic, Pro, Support24x7 }` · `SubscriptionStatus { Active, Trial, PastDue, Cancelled }` · `MapProvider { MapLibreVector, OsmRaster }`.

**DTOs nuevos** (un archivo por área en `RackPulse.Contracts/Dtos/`, todos `sealed record`):

| Archivo | DTOs |
|---|---|
| `SiteDtos.cs` | `GeoPoint(double Lat, double Lon)` · `SiteDto(Id, Name, Address, GeoPoint, FloorCount, RackCount, OutletCount)` · `FloorDto(Id, SiteId, Name, Level, PlanWidthPx, PlanHeightPx, PxPerMeter)` · `RoomDto(Id, FloorId, Name, IReadOnlyList<PlanPoint> Outline)` · `PlanPoint(double X, double Y)` (`readonly record struct`) |
| `FloorPlanDtos.cs` | `FloorPlanDto(FloorId, Rooms, Racks, Outlets, CableRuns)` · `RackPlacementDto(RackId, PlanPoint, double RotationDeg)` · `OutletPlacementDto(OutletId, PlanPoint, RoomId?)` · `CableRunDto(Id, PortId? FromPort, OutletId? ToOutlet, IReadOnlyList<PlanPoint> Vertices, CableBendOrder FirstBend, string Label)` |
| `RackEditDtos.cs` | `RackFaceDto(RackId, RackFace, HeightU, IReadOnlyList<RackDeviceDto> Devices)` · `RackDevicePlacementDto(DeviceId, int PositionU, RackFace Face)` |
| `LanDtos.cs` | `NetworkDto(Id, NetworkKind, Name, int? VlanTag, string Cidr, string? Gateway, string ColorTokenKey)` · `WlanDto(Id, Ssid, WlanSecurity, WlanBand, NetworkId, bool Hidden)` · `PortAssignmentDto(PortId?, OutletId?, NetworkId, PlanPoint?)` |
| `ResourceDtos.cs` | `FloorRowDto` · `RoomRowDto` · `DeviceRowDto` · `PortRowDto` · `ConnectionRowDto` (filas planas para tablas, con nombres ya resueltos) |
| `ActivityDtos.cs` | `ActivityEntryDto(Id, DateTimeOffset At, ActivitySeverity, ActivityCategory, UserId?, string UserName, string Message, string? Target)` · `ActivityFilterDto(From?, To?, Severities, Categories, UserId?, string? Text)` · `PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)` |
| `LibraryDtos.cs` | `DeviceTemplateDto(Id, Vendor, Model, DeviceKind, HeightU, IReadOnlyList<TemplatePortDto> Ports)` · `TemplatePortDto(int Number, PortMedium, RackFace Face, int Row, int Column, bool PoE)` |
| `ProjectDtos.cs` | `ProjectDto(Id, Name, Customer, SiteIds, RackIds, DateOnly Created, string Status)` |
| `UserDtos.cs` | `UserDto(Id, Name, Email, UserRole, Permission, bool Active, DateTimeOffset? LastSeen)` · `RoleDto(RoleId, UserRole, Permission Defaults)` |
| `SettingsDtos.cs` | `MapSettingsDto(MapProvider, string StyleUrl, string TileUrlTemplate, string Attribution, GeoPoint DefaultCenter, double DefaultZoom)` · `ExportSummaryDto(int Sites, int Racks, int Ports, int CableRuns)` |
| `BillingDtos.cs` | `PlanDto(SubscriptionPlan, Name, decimal MonthlyPrice, IReadOnlyList<string> Features)` · `SubscriptionDto(Id, CustomerId, SubscriptionPlan, SubscriptionStatus, DateOnly Renews)` · `CustomerDto(Id, Name, TaxIdMasked, Email, IReadOnlyList<SubscriptionDto>)` · `InvoiceDto(Id, CustomerId, DateOnly, decimal Amount, string Status)` |

**Servicios nuevos** (`RackPulse.Contracts/Services/`, todos asíncronos como en ADR-001 §4):

| Interfaz | Operaciones | Consumidor |
|---|---|---|
| `ISiteQueryService` | `GetSitesAsync` · `GetFloorsAsync(SiteId)` · `GetFloorPlanAsync(FloorId)` | ORC-186, 187, 188, 189 |
| `IFloorPlanEditService` | `PlaceRackAsync` · `MoveRackAsync` · `AddCableRunAsync(CableRunDto)` · `UpdateCableRunAsync` · `RemoveCableRunAsync(CableRunId)` | ORC-187 |
| `IRackLayoutEditService` | `GetRackFaceAsync(RackId, RackFace)` · `MoveDeviceAsync(RackDevicePlacementDto)` · `AddDeviceFromTemplateAsync(RackId, DeviceTemplateId, int PositionU, RackFace)` · `RemoveDeviceAsync(DeviceId)` | ORC-187 |
| `INetworkService` | `GetNetworksAsync` · `SaveNetworkAsync` · `DeleteNetworkAsync` · `GetWlansAsync` · `SaveWlanAsync` · `DeleteWlanAsync` · `GetPortAssignmentsAsync(FloorId)` · `AssignAsync(PortAssignmentDto)` · `UnassignAsync` | ORC-188 |
| `IResourceQueryService` | `GetFloorRowsAsync` · `GetRoomRowsAsync` · `GetDeviceRowsAsync` · `GetPortRowsAsync` · `GetConnectionRowsAsync` (la pestaña Locales reutiliza `ISiteQueryService.GetSitesAsync`) | ORC-189 |
| `IActivityLogService` | `QueryAsync(ActivityFilterDto, int page, int pageSize)` → `PagedResult<ActivityEntryDto>` | ORC-189 |
| `IDeviceLibraryService` | `GetTemplatesAsync` · `GetTemplateAsync(DeviceTemplateId)` · `SaveTemplateAsync` · `DeleteTemplateAsync` | ORC-190 (y lectura desde ORC-187) |
| `IProjectService` | `GetProjectsAsync` · `GetProjectAsync(ProjectId)` · `SaveProjectAsync` · `LinkAsync` / `UnlinkAsync` | ORC-191 |
| `IUserDirectoryService` | `GetUsersAsync` · `GetRolesAsync` · `InviteAsync` · `UpdateUserAsync` · `DeactivateAsync` | ORC-191 |
| `IAppSettingsService` | `GetMapSettingsAsync` · `SaveMapSettingsAsync` (en memoria) | ORC-191, y lectura desde ORC-186 |
| `IDataExchangeService` | `ExportAsync(Stream)` → `ExportSummaryDto` · `ImportAsync(Stream)` → `ExportSummaryDto` (JSON del estado en memoria) | ORC-191 |
| `IBillingService` | `GetPlansAsync` · `GetSubscriptionsAsync` · `GetCustomersAsync` · `GetCustomerAsync(CustomerId)` · `GetInvoicesAsync(CustomerId)` | ORC-191 |

El tema Dark/Light de Configuración usa el `IThemeService` que ya existe en `RackPulse.App/Services` (ORC-160). No necesita contrato nuevo.

**Mock** (`RackPulse.Mock/`, propiedad del orquestador dentro de C2):

- `MockWorkspaceStore.cs`: un estado en memoria único y coherente con las pantallas. Cliente «Acme Industrial», local «HQ Madrid» y local «Sede Central (HQ)» con planta P0, CPD · MDF, `RACK-CPD-01`, rosetas, VLANs, WLAN, usuarios, proyectos, plantillas, actividad y suscripciones. Se siembra de forma determinista, con GUIDs fijos.
- Una clase por servicio: `MockSiteService.cs`, `MockFloorPlanEditService.cs`, `MockRackLayoutEditService.cs`, `MockNetworkService.cs`, `MockResourceQueryService.cs`, `MockActivityLogService.cs`, `MockDeviceLibraryService.cs`, `MockProjectService.cs`, `MockUserDirectoryService.cs`, `MockAppSettingsService.cs`, `MockDataExchangeService.cs` y `MockBillingService.cs`. Todas leen y escriben en `MockWorkspaceStore`, y las ediciones registran una entrada de actividad.
- `ServiceCollectionExtensions.cs`: `AddMockData()` registra todas como singleton en el mismo bloque. Ningún módulo toca este archivo.

**Esqueletos en `RackPulse.App`** (el orquestador los crea en C2; después pasan al dueño de §11.4):

- `Services/INavigationService.cs`: todas las constantes nuevas de `PageKeys` (`Sites`, `FloorPlan`, `FloorPlanEditor`, `RackOnPlan`, `RackEditor`, `Networks`, `Wlan`, `PortAssignment`, `Resources`, `Activity`, `Library`, `Projects`, `ProjectDetail`, `Users`, `Settings`, `Billing`).
- `Services/NavigationService.cs`: todas las entradas del mapa clave → página.
- `Views/ShellPage.xaml`: todos los `NavigationViewItem`, en el orden de `design/source/ui.py · NAVITEMS`.
- `App.xaml.cs`: todos los `AddTransient<…ViewModel>()` de §11.4.
- Cada `Page` y cada `ViewModel` de §11.4 como clase vacía que compila: un título y `ObservableObject`.
- `Controls/FloorPlan/FloorPlanCanvas.cs` y `Controls/FloorPlan/FloorPlanLayer.cs` con esta API de capas:

  ```csharp
  public abstract class FloorPlanLayer : Canvas {
      public FloorPlanCanvas? Owner { get; internal set; }
      public virtual void OnPlanLoaded(FloorPlanDto plan) { }
      public virtual bool HandlePointer(PlanPoint p, PointerRoutedEventArgs e) => false; // true = consumido
  }
  public sealed class FloorPlanCanvas : Canvas {
      public void Load(FloorPlanDto plan);
      public void AddLayer(FloorPlanLayer layer);   // orden de inserción = orden Z
      public PlanPoint ToPlan(Point local); public Point ToLocal(PlanPoint p);
  }
  ```

  `FloorPlanCanvas` usa el mismo esquema de zoom que el rack (§6): `ScrollViewer` con `ZoomMode="Enabled"` y `ChangeView`.

Tras C2, `ShellPage.xaml`, `INavigationService.cs`, `NavigationService.cs`, `App.xaml.cs`, `UniFiTheme.xaml` y todo `RackPulse.Contracts`/`RackPulse.Mock` quedan **cerrados** para los módulos. Si un módulo necesita cambiarlos, lo pide al orquestador.

#### 11.4 Los 10 módulos nuevos (`ORC-186`–`ORC-191`, ejecutables en paralelo tras C2)

Rutas bajo `RackPulse.App/`. Cada issue es dueño **exclusivo** de lo que figura en su fila.

| Issue | Pantallas | Páginas (`Views/…`) | ViewModels (`ViewModels/…`) | Controles y otros |
|---|---|---|---|---|
| **ORC-186** M2-12 · Locales | D01, D02 (+ L) | `Sites/SitesMapPage.xaml(.cs)` · `Sites/FloorPlanPage.xaml(.cs)` (solo lectura) | `Sites/SitesMapViewModel.cs` · `Sites/FloorPlanViewModel.cs` | `Controls/Map/MapLibreHost.cs` (envoltorio de `WebView2`) · `Controls/Map/SiteLocationTooltip.xaml(.cs)` (tooltip de localización: un único `Popup`, igual que §1) · `Assets/Map/maplibre-host.html` · `Assets/Map/maplibre-host.js` · `Controls/FloorPlan/FloorPlanCanvas.cs` · `Controls/FloorPlan/FloorPlanLayer.cs` · `Controls/FloorPlan/RoomLayer.cs` · `Controls/FloorPlan/OutletLayer.cs` |
| **ORC-187** M2-13 · Racks en plano, trazado UTP y Editor Front/Back | D03, D04, D05, D32 (+ L) | `Sites/RackOnPlanPage.xaml(.cs)` · `Sites/FloorPlanEditorPage.xaml(.cs)` · `Racks/RackEditorPage.xaml(.cs)` (conmutador Front/Back) | `Sites/RackOnPlanViewModel.cs` · `Sites/FloorPlanEditorViewModel.cs` · `Racks/RackEditorViewModel.cs` | `Controls/FloorPlan/RackPlacementLayer.cs` · `Controls/FloorPlan/CableRoutingLayer.cs` · `Controls/FloorPlan/CableRunTool.cs` · `Controls/FloorPlan/OrthogonalCableRouter.cs` · `Controls/RackEditor/RackFaceEditorCanvas.cs` · `Controls/RackEditor/USlotDropTarget.cs` |
| **ORC-188** M2-14 · Redes | D15, D16, D17, D18 (+ L) | `Networks/NetworksPage.xaml(.cs)` (LAN/VLAN) · `Networks/WlanPage.xaml(.cs)` · `Networks/PortAssignmentPage.xaml(.cs)` | `Networks/NetworksViewModel.cs` · `Networks/WlanViewModel.cs` · `Networks/PortAssignmentViewModel.cs` | `Controls/Networks/NetworkEditorDialog.xaml(.cs)` (modal D16) · `Controls/Networks/WlanEditorDialog.xaml(.cs)` · `Controls/FloorPlan/PortAssignmentLayer.cs` |
| **ORC-189** M2-15 · Recursos y Actividad | D19, D20, D21 (+ L) | `Resources/ResourcesPage.xaml(.cs)` (6 pestañas: Locales, Pisos, Habitaciones, Dispositivos, Puertos, Conexiones) · `Activity/ActivityPage.xaml(.cs)` | `Resources/ResourcesViewModel.cs` · `Activity/ActivityViewModel.cs` | `Controls/Resources/ResourceTable.cs` · `Controls/Activity/ActivityFilterBar.xaml(.cs)` |
| **ORC-190** M2-16 · Librería de dispositivos | D22, D23 (+ L) | `Library/DeviceLibraryPage.xaml(.cs)` | `Library/DeviceLibraryViewModel.cs` · `Library/DeviceTemplateEditorViewModel.cs` | `Controls/Library/DeviceTemplateEditorDialog.xaml(.cs)` (modal D23) · `Controls/Library/DeviceFaceEditorCanvas.cs` (puertos arrastrables, Front/Back) |
| **ORC-191** M2-17 · Proyectos, Usuarios, Configuración, Pagos | D24–D31 (+ L) | `Projects/ProjectsPage.xaml(.cs)` · `Projects/ProjectDetailPage.xaml(.cs)` · `Users/UsersPage.xaml(.cs)` · `Settings/SettingsPage.xaml(.cs)` (Apariencia y mapa · Importar/Exportar) · `Billing/BillingPage.xaml(.cs)` | `Projects/ProjectsViewModel.cs` · `Projects/ProjectDetailViewModel.cs` · `Users/UsersViewModel.cs` · `Settings/SettingsViewModel.cs` · `Billing/BillingViewModel.cs` | `Controls/Users/AddUserDialog.xaml(.cs)` (D27) · `Controls/Billing/CustomerCardPanel.xaml(.cs)` (D31) |

`D06` (lista de racks), `D07`–`D10` (detalle de rack), `D11`/`D12` (rosetas) y `D13`/`D14` (equipos) ya están cubiertas por ORC-161 y por M2 (§11.2), y por las páginas `OutletsPage` y `EndpointsPage` existentes. Ningún módulo nuevo las toca.

**Reglas de trazado UTP (ORC-187, `OrthogonalCableRouter` + `CableRunTool`)**, según `D32` y `design/source/check_utp.py`:

- **Clic, mover, clic, sin arrastrar:**
  - El primer clic sobre un origen válido (puerto de rack o roseta) fija el ancla.
  - Al mover el puntero sin botón pulsado, se ve la «trayectoria viva».
  - Cada clic en una zona vacía fija un vértice y empieza un nuevo tramo en L.
  - El clic sobre un destino válido termina el cable. `Esc` cancela y `Retroceso` quita el último vértice.
  - No se usan `PointerPressed` + `PointerMoved` con el botón pulsado.
- **Solo tramos horizontales y verticales, con esquinas de 90° rectas** (sin redondeo ni `BezierSegment`). Cada tramo entre A y B es una L con codo en `(B.X, A.Y)` (`HorizontalFirst`) o en `(A.X, B.Y)` (`VerticalFirst`).
- **Inversión automática H→V / V→H:**
  - El orden inicial lo marca el eje dominante del movimiento: si `|dx| ≥ |dy|`, primero en horizontal.
  - El orden se invierte solo si el codo cae dentro de un muro o una habitación ajena, o si un tramo quedaría colineal y solapado con otro cable sin carril libre.
  - El usuario puede forzar la inversión con `Espacio`.
  - El resultado se guarda en `CableRunDto.FirstBend`.
- **Separación exacta de 1 px, sin solapamiento:**
  - Los tramos paralelos que comparten corredor (colineales y solapados más de 0,5 px) se reparten en carriles.
  - Desplazamiento de cada carril: `lane × (strokeWidth + 1)`, con `strokeWidth = 2 px`, es decir, paso de 3 px y hueco libre de **exactamente** 1 px.
  - Los cruces perpendiculares están permitidos.
  - El enrutador es una función pura (`Route(IReadOnlyList<PlanPoint> clicks, IReadOnlyList<CableRunDto> existing) → IReadOnlyList<PlanPoint>`) con la misma comprobación que `check_utp.py`, para poder verificarla sin UI.

## Consecuencias

**A favor**

- El hover no hace E/S, no reserva memoria y no pasa por layout: como mucho 4 asignaciones de pincel y un cambio de contenido en un `Popup` ya abierto. El objetivo de 16 ms tiene margen.
- El cambio de tema cuesta unas 10 asignaciones por chasis, sin recorrer puertos.
- Si el plan A no basta, el Plan B solo cambia el interior de los chasis. Las API de §11.2 lo aíslan del resto.
- El zoom no provoca relayout, y el `Popup` sin padre mantiene el tooltip legible a cualquier escala.
- Ningún archivo tiene dos dueños. Los puntos calientes (navegación, `App.xaml.cs`, shell, contratos, mock y tema) se modifican en bloque, una sola vez, por el orquestador, y los 10 módulos pueden trabajar en paralelo.

**En contra**

- La escala de 880 px por 19" no es proporcional a 44 px/U. Se acepta porque es un esquema, no un plano a escala, y porque prima la legibilidad de 48 puertos por fila.
- Sin `TextBlock` por puerto, el número solo se ve en el tooltip o en el panel lateral, salvo las etiquetas de grupo.
- Precalcular las trazas de todo el rack traslada el coste a la carga. En la Fase 2, `RackPulse.Data` también tendrá que devolver todo el rack en menos de 500 ms (ya avisado en ADR-001).
- Los bloques C1 y C2 concentran trabajo en el orquestador y van antes de las olas que dependen de ellos.
- Las API públicas de §11.2 y §11.3 quedan fijadas. Cambiarlas exige actualizar este ADR.

## Prohibido en M2 y en los módulos `ORC-186`–`ORC-191`

- `ToolTipService`, `ToolTip`, `TeachingTip` o `Popup` por puerto.
- `UserControl`, XAML, bindings, `VisualStateManager` o lambdas o manejadores distintos por puerto (solo el método compartido de `ChassisBase`, §2).
- Llamar a un servicio durante el hover.
- Usar `Viewbox` para el zoom del rack o del plano.
- Definir colores hex fuera de `UniFiTheme.xaml`.
- SQLite, EF Core, migraciones, repositorios o persistencia de cualquier tipo hasta GATE-01.
- Mapbox o cualquier proveedor de mapas con token propietario.
- Capturar datos de pago reales.
