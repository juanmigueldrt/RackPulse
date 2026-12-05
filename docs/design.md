# Diseño y accesibilidad

> Estado real a 2026-12-02. **[Hecho]** = comprobado en código o capturas. **[No verificado]** = no se encontró evidencia.
> Producto: `PRODUCT.md`. Arquitectura: `docs/architecture.md`. Decisión de render: `docs/adr/ADR-002-render-y-hover.md`.

## Dirección

- Minimalismo técnico tipo Ubiquiti UniFi: superficies planas sin acrílico, bordes de 1 px, acento azul único, datos en mono.
- **Tres modos de tema:** claro (por defecto), oscuro y automático, que sigue el modo de aplicaciones de Windows y cambia en caliente (`ThemeMode` y `ThemeModePolicy` en `Core/Appearance`; `ThemeService` lo aplica). El selector vive solo en Configuración, como tres botones de icono (sol, luna y equipo); la paleta de comandos ofrece claro y oscuro. El pie del shell ya no lo muestra.
- El modo elegido se guarda por máquina en `%LocalAppData%\RackPulse\ui-preferences.json` (clave `theme`), fuera de la base de datos: es una preferencia del equipo, no un dato del inventario. Si el archivo falta o no se entiende, se usa el claro. La verificación automática no lo lee ni lo escribe.
- App de escritorio Windows, pensada para uso con ratón (el hover es el flujo central). No hay evidencia de diseño táctil.
- Idiomas de la interfaz: es-ES y en-US (`Strings/`).

## Design System Fluent 2 (en transición, ORC-243 a ORC-250)

El diseño migra del estilo UniFi al kit «Windows UI kit» (Fluent 2, v3.1). La dirección de arriba describe el estado **anterior** a ORC-247; las decisiones del dueño son:

1. **Opción C, reemplazo directo.** `Colors.xaml`, `Typography.xaml`, `Metrics.xaml` y `Controls.xaml` sustituyen a `UniFiTheme.xaml` en bloque (hecho en ORC-247), sin capa puente permanente.
2. **Acento = acento del sistema Windows.** Prohibido sobrescribir `SystemAccentColor*` y `AccentButton*` con valores fijos.
3. **Superficies translúcidas Fluent 2 y Mica** (Card Background, Layer, Smoke, Solid Background, Mica, Acrylic). Mica y su respaldo en Win10 se aplican en ORC-248.
4. **Colores de dominio de red conservados:** `RpLinkUp`, `RpLinkDown`, `RpPoe` y `RpPortFree` (y sus pinceles) no cambian en ningún tema.
5. **Regla de color:** ningún color fuera de los diccionarios de tema de `Themes/`.
6. **Escala tipográfica Fluent 2** (Caption 12, Body 14, Subtitle 20, Title 28…) en ORC-245.

**Estado tras ORC-247:** `App.xaml` fusiona, en este orden, `XamlControlsResources`, `Colors.xaml`, `Typography.xaml`, `Metrics.xaml`, `Controls.xaml` e `Icons.xaml`. `UniFiTheme.xaml` fue eliminado; las vistas se migran en ORC-249.

### `Themes/Colors.xaml` (ORC-244)

Fuente de los tokens de color Fluent 2. Si este documento y el XAML difieren, manda el XAML. Temas: `Light`, `Dark`, `Default` (copia exacta de `Dark`) y `HighContrast`, con las mismas claves en los cuatro (validado por script). `HighContrast` usa solo recursos `SystemColor*`.

- `Ds<Grupo><Nombre>Color|Brush`: catálogo del kit. Grupos: `Fill`, `Stroke`, `Bg` (Solid, Card, Layer, Smoke, Mica, Acrylic), `Shell`. `DsElevation*Brush` son degradados verticales (solo Brush).
- `Rp<Nombre>Color|Brush`: tokens semánticos para la sustitución: `RpCanvas`, `RpSurface`, `RpSurfaceHover`, `RpElevated`, `RpBorder`, `RpTextPrimary`, `RpTextSecondary`, `RpOnAccent` y los de dominio.
- Acento: `DsFillAccent*Brush`, `DsFillAccentText*Brush`, `RpAccentBrush`, `RpAccentHoverBrush`, `RpAccentPressedBrush` solo referencian `SystemAccentColor*`. Por eso `RpAccentColor`, `RpAccentHoverColor` y `RpAccentPressedColor` **ya no existen**; nada fuera de `Themes/` los usa.
- Los `Rp*Color` de `Light`/`Dark` son literales: `ThemeService` lee `RpTextPrimaryColor`, `RpTextSecondaryColor`, `RpSurfaceHoverColor` y `RpElevatedColor` como `Color`, y `AutoVerifyRunner` lee `RpLinkDownColor`. Varios son translúcidos (kit): `AppWindow.TitleBar` ignora el alfa, así que ORC-247/248 debe revisar los botones de sistema.
- `RpLinkDownBrush` conserva `StaticResource` sobre su color.
- `RpSurfaceBrush` es translúcido (capa de tarjeta sobre Mica): sirve para tarjetas, nunca para superficies flotantes. Los `ContentDialog` (XAML y los creados en código) usan `DsBgSolidBaseBrush`, opaco, para que el contenido de la página no se transparente (ORC-250).
- Filas de píldoras cuyo ancho creció con el mínimo de 12 px (IP + MAC en `PortTraceTooltip`, estado + coordenadas en la tarjeta de local) usan `Controls/WrapPanel` y bajan de línea en lugar de recortarse (ORC-250).
- Mobiliario del plano (ORC-268): `RpPlanFurnitureFill`, `RpPlanFurnitureStroke`, `RpPlanFurnitureDetail`, `RpPlanFurnitureArchitecture` y `RpPlanFurnitureLabel` (`Color` y `Brush`, en los cuatro temas; en `HighContrast` apuntan a `SystemColor*`). Tamaño de su etiqueta: `RpPlanFurnitureLabelFontSize` en `Typography.xaml`.
- Paredes del plano (Editor de planos v2): `RpPlanWallSolid` (muro macizo), `RpPlanWallLight` (tabique ligero), `RpPlanWallGlass` (acristalado) y `RpPlanWallGuide` (cuerda y circunferencia guía discontinuas) (`Color` y `Brush`, en los cuatro temas; en `HighContrast` apuntan a `SystemColor*`). Nodos P1/P2 y tirador usan el acento del sistema (`RpAccent`); el relleno de sala sigue siendo `RpPlanRoomFill*`. No existen tokens de ejes arquitectónicos ni de zona fuera de alquiler: no hay entidad que los respalde.
- El kit no trae estilos de barra de título activa/inactiva. Accent Acrylic (azul fijo) no se incluye.

## Sistema anterior (UniFi, retirado en ORC-247)

Histórico: `Themes/UniFiTheme.xaml` ya no existe (ver git, commit anterior a ORC-247). Los valores vigentes están en `Themes/*.xaml`; los de la tabla siguiente son solo referencia del diseño previo.

### Tokens de color (`Rp*Color`; cada uno tiene su `Rp*Brush`)

| Clave | Dark | Light | Uso |
|---|---|---|---|
| `RpCanvasColor` | `#13151A` | `#F4F5F7` | Fondo de página y panel de navegación |
| `RpSurfaceColor` | `#1C1F26` | `#FFFFFF` | Tarjetas |
| `RpSurfaceHoverColor` | `#232731` | `#EEF0F4` | Hover de superficie |
| `RpElevatedColor` | `#252932` | `#FFFFFF` | Superficie elevada (uso no comprobado en detalle) |
| `RpBorderColor` | `#2E333D` | `#DFE2E8` | Bordes |
| `RpAccentColor` | `#006FFF` | `#006FFF` | Acento |
| `RpAccentHoverColor` | `#005FDB` | `#005FDB` | Acento en hover |
| `RpAccentPressedColor` | `#004FB8` | `#004FB8` | Acento pulsado |
| `RpOnAccentColor` | `#FFFFFF` | `#FFFFFF` | Texto sobre acento |
| `RpLinkUpColor` | `#00C853` | `#00A846` | Enlace activo |
| `RpPoeColor` | `#FFAB00` | `#E09600` | PoE |
| `RpPortFreeColor` | `#5C6470` | `#A0A7B2` | Puerto libre |
| `RpLinkDownColor` | `#FF5C5C` | `#D93636` | Cable averiado (anotado, ORC-271), avisos |
| `RpTextPrimaryColor` | `#F2F4F7` | `#13151A` | Texto principal |
| `RpTextSecondaryColor` | `#9AA2AF` | `#5C6470` | Texto secundario |

- **15 colores** por tema. Además `SystemAccentColor` y 6 variantes, y reasignaciones de `NavigationView*` y `AccentButton*` a estos tokens.
- **Alto contraste:** el diccionario `HighContrast` redefine solo los pinceles con colores de sistema (`SystemColorWindowColor`, `…HighlightColor`, etc.). No tiene `Color` propios.
- **[Hecho]** `RpLinkDownBrush` usa `StaticResource` sobre el color; el resto usa `ThemeResource`. En la práctica los diccionarios por tema lo resuelven igual (`M2-11-medicion.md §6`).
- `design/source/RackPulse.variables.json` es la exportación de variables del diseño. **[No verificado]** que coincida hoy con el XAML (no se comparó).

### Tipografía y métricas

| Token | Valor |
|---|---|
| `RpFontFamily` | Segoe UI Variable |
| `RpMonoFontFamily` | Cascadia Code, Consolas |
| Estilos de texto | `RpTitleTextStyle` 20 SemiBold · `RpSubtitleTextStyle` 14 SemiBold · `RpBodyTextStyle` 13 · `RpCaptionTextStyle` 11 secundario · `RpMonoTextStyle` 12 |
| `RpCornerRadius` | 6 |
| `RpBorderThickness` | 1 |
| `RpSpacingS / M / L` | 8 / 16 / 24 |
| `RpPaddingS / M / L` | 8 / 16 / 24 |

### Estilos

| Estilo | Tipo | Notas |
|---|---|---|
| `RpCardStyle` | `Border` | Superficie, borde 1 px, radio 6, padding 16 |
| `RpPrimaryButtonStyle` | `Button` | Base `AccentButtonStyle`; estados por `AccentButton*` |
| `RpSubtleButtonStyle` | `Button` | Fondo transparente con borde |
| `RpDialogScrollViewerStyle` | `ScrollViewer` | `Padding="0,0,16,0"` para que la barra no pise los campos (`ORC-230A`) |

### Iconos (`Themes/Icons.xaml`, 81 líneas)

- 21 geometrías `RpIcon*`: rack, switch, patch panel, router, roseta, PC, AP, cámara, impresora, PoE, aviso, dispositivos, pin y 8 tipos de hostelería (TPV, comandero, datáfono, KDS, altavoz, cartelería, VoIP…).
- **Convención** (`P3-0 §4`): todo `PathIcon` menor de 20 px va dentro de `<Viewbox Width="N" Height="N">`, sin tamaño propio.
- La navegación y algunos botones usan `FontIcon` con glifos de Segoe Fluent (`ShellPage.xaml`).

### Regla «ningún color fuera del tema»

Se buscaron `#RRGGBB` y `#AARRGGBB` en `.xaml`, `.cs`, `.html` y `.js` de `src/` (sin migraciones).

- **XAML: cumple.** Ningún hex fuera de `Themes/` (`Colors.xaml`). Tampoco hay colores con nombre en atributos XAML.
- **Excepciones en C# (ninguna en XAML):**

| Ruta | Qué es | Valoración |
|---|---|---|
| `Core/Connections/ConnectionVisualHelper.cs` | Paleta de colores de cable por nombre («azul», «rojo»…) y respaldos por estado/tipo, comentados con su token equivalente (`RpLinkDown`, `RpPortFree`, `RpLinkUp`, `RpAccent`…) | `Core` no ve el tema. Los respaldos duplican tokens; el color de cable es dato del usuario |
| `Data/Reports/PdfReportTheme.cs` | Paleta propia del PDF impreso (claro, 30 hex) con el mismo acento `#006FFF` | Medio distinto (papel). No usa los tokens |
| `App/Controls/FloorPlan/DevicePalettePanel.xaml.cs` (l. 382, 383, 567) | `Color.FromArgb(…, 0x00, 0x6F, 0xFF)` como respaldo del acento y del fantasma de arrastre | **Excepción real**: debería leer `RpAccentColor` |
| `App/Controls/Ports/PortVisualFactory.cs` (l. 70) | Solo un comentario con `#1C1F26` | Inocua |
| `App/Diagnostics/AutoVerifyRunner.cs` (l. 436-437) | Valores esperados `#D93636` / `#FF5C5C` para comprobar el recurso | Inocua (prueba) |
| `App/Controls/Ports/PortVisualFactory.cs`, `PortAssignmentLayer.cs`, `CompositionPortPalette.cs`, `Services/ThemeService.cs` | `Colors.Gray` como respaldo si falta el recurso | Menor |
| `App/Services/FloorPlanAssetImporter.cs` (l. 187) | `Colors.White` como fondo al rasterizar un PDF de plano | Menor |

### Chincheta de dispositivo

- Diseño en `design/RackPulse-iconos.figcraft` (previsualización `design/previews/I01-chincheta-dispositivo.png`): gota de línea fina con la cabeza circular arriba y la punta abajo, **sin círculo central ni anillo en la punta**. Rejilla 20×29, trazo de 1,25 aprox.
- El glifo del dispositivo va dentro de la cabeza. **La punta es la coordenada real** del elemento.
- **Cada chincheta lleva el icono de su dispositivo:** rack, o el equipo conectado a la roseta (PC, cámara, punto de acceso, impresora, TPV…, según `EndpointKindCatalog`); una roseta libre lleva el icono de roseta. El tipo llega en `OutletPlacementDto.EndpointKind`.
- **Encuadre** (`Core/Canvas/PinLayoutEngine.cs`, compartido por las capas con `PlanPinLayout`): las chinchetas vecinas nunca se montan. La punta no se mueve; lo que gira es la cabeza alrededor de la punta, con el icono siempre derecho. Un grupo cercano conserva un giro común (queda en rejilla) y solo se giran una a una las que aún se pisan. Las etiquetas toman el primer hueco libre (debajo, encima, derecha, izquierda); la que no cabe se oculta y aparece al señalar o seleccionar su chincheta.
- La chincheta de un rack gira con el rack (tecla `R` en «Rack en plano» y en el editor).
- **Giro manual de una roseta:** en el bloque «Selección» del editor de planos (ORC-252; el visor se retiró y la tecla `R` de roseta no se migró), con una roseta seleccionada, «Girar chincheta» la gira 45° y «Giro automático» la devuelve al encuadre. Se guarda en `Outlets.PinAngleDeg` (nulo = automático; migración `OutletPinAngle`) con `ISiteCommandService.SetOutletPinAngleAsync`, entra en deshacer y en la copia JSON, y el encuadre lo respeta: son las vecinas las que se apartan.
- **Quitar chinchetas (ORC-251):** en el editor de planos, con un rack o una roseta / endpoint seleccionado (herramienta Selección), `Supr`, el botón «Quitar del plano» del inspector o el menú de clic derecho lo desanclan del plano (sigue en el inventario; Deshacer lo devuelve). «Eliminar definitivamente…» pide confirmación y no es deshacible. En el mapa de locales, «Quitar pin del mapa» pone `Sites.HasLocation = false` (conserva las coordenadas; migración `SiteLocationOptional`) y el local deja de pintar pin; «Ajustar ubicación» lo restaura.
- Estados: normal (color de estado en el trazo), seleccionado o con el cursor encima (acento y trazo más grueso), aviso (ámbar). El relleno es el de la superficie para que se lea sobre el plano o el mapa.
- Implementaciones:
  - Plano de planta: `DevicePin` en `Controls/FloorPlan/PinGeometry.cs`. Lo usan `OutletLayer` y `RackPlanBackdropLayer` (rosetas) y `RackPlacementLayer` y `PlanRackMarkerLayer` (racks).
  - Mapa de locales: SVG en `Assets/Map/maplibre-host.js` con estilos en `maplibre-host.html`; el glifo interior es el de rack.
- **Tamaño único: 20 × 29 px** (`PinGeometry.StandardWidth`; icono de 10 px) en planos y mapa, para que todo dispositivo se vea igual. En el mapa lo fija `.rp-marker` (25 × 31,667 px de caja para un contorno de 20 × 29). Cambiar el tamaño exige tocar los dos sitios.
- Los racks conservan debajo su huella a escala (contorno fino y barra de la puerta) porque indica el espacio real; la chincheta tiene la punta en el centro del rack.
- Los marcadores de puertos de `PortAssignmentLayer` no usan chincheta: representan puertos y SSID repartidos alrededor de un equipo, no dispositivos.

### Icono de la aplicación

`Assets/AppIcon.ico`: tres armarios rack de línea sobre fondo oscuro, con LED en el acento. Tamaños 16, 24, 32, 48, 64 y 256 px. Fuente en `design/RackPulse-iconos.figcraft` (previsualización `design/previews/I02-icono-aplicacion.png`).

## Componentes propios

Todos en `src/RackPulse.App/Controls/`.

| Componente | Ruta | Qué es |
|---|---|---|
| `RackCanvas`, `RackFrame` | `Rack/` | Lienzo del rack: coloca chasis por U (1U = 44 px, frontal de 880 px), gestiona hover, resaltado de pareja y un único tooltip |
| `ChassisBase` y `SwitchChassis`, `PatchPanelChassis`, `RouterChassis`, `ChassisFactory` | `Chassis/` | Chasis vectoriales 1U/2U. `ChassisBase` hereda de `Canvas`, hospeda la capa de composición y lanza `PortHoverStarted/Ended` y eventos de arrastre |
| `PortVisualFactory`, `PortVisualState`, `CompositionPortPalette` | `Ports/` | Estados visuales de puerto documentados (ORC-271: Conectado, Incompleto —ámbar `RpPoe`, sin LED rojo—, Planificado —contorno `DsFillSystemAttention`—, Averiado —`RpLinkDown`—, Libre, Deshabilitado; PoE, hover, pareja). Leyenda de `RackDetailPage` con pie «Estado documentado · sin telemetría» y pinceles compartidos por chasis |
| `PortTooltipHost`, `PortTraceTooltip`, `TraceHopPresenter`, `TooltipPlacement` | `Tooltip/` | Un solo `Popup` por rack; cuatro filas de salto y banda de aviso reutilizadas |
| `RackFaceEditorCanvas`, `USlotDropTarget` | `RackEditor/` | Editor frontal/trasero con arrastrar plantillas y cablear puerto a puerto |
| `InfiniteCanvasHost` y capas | `Canvas/` | Lienzo infinito con pan/zoom y rejilla mundial |
| `FloorPlanCanvas`, capas de sala, cable, rack y asignación | `FloorPlan/` | Plano de planta por capas; `DevicePalettePanel` |
| `DevicePalettePanel` (modos), `FurnitureLayer`, `FurnitureRenderer` | `FloorPlan/` | ORC-268: `SelectorBar` Dispositivos \| Mobiliario (la búsqueda filtra el modo activo). El mobiliario es una capa intermedia: se pinta en `RackPlanBackdropLayer` sobre fondo y salas y bajo rosetas/chinchetas, cables y racks; su capa de entrada gana a la selección de salas y pierde ante chinchetas, cables y racks. Etiqueta horizontal bajo la forma girada. Los atajos del mueble respetan el foco de texto (`EditorKeyboardGuard`) |
| `WallLayer`, `WallDrawingLayer`, `WallVisual`, `WallPropertiesPanel` | `FloorPlan/`, `Views/Sites/FloorPlanEditorPage.Walls.cs` | Editor de planos v2. Las paredes (recta o arco circular de P1 a P2, grosor físico en cm, tipo Macizo/Ligero/Acristalado) se pintan en `RackPlanBackdropLayer` **entre salas y mobiliario**: un `Path` con su propia geometría (un `ArcSegment` por debajo de 179,9°; dos de 90° por el punto medio por encima) y `StrokeThickness = max(CmToPx, 1/zoom)`; las acristaladas añaden un segundo trazo interior con el color de superficie que deja dos bordes de al menos 1 px de pantalla (si el hueco no llega a 1 px se ven como trazo único). `WallLayer` (entre la selección de salas y el mobiliario) selecciona, mueve y arrastra P1/P2 y el tirador central; el cromo (nodos, tirador, guías, píldoras de cota y chip de snap) mantiene tamaño constante en pantalla y no hace trabajo por fotograma sin selección. `WallDrawingLayer` dibuja con **W** (recta) y **C** (curva: P1, P2 y curvatura en vivo; Mayús = pasos de 15°, Alt = sin snap; Esc o clic derecho termina). Las herramientas no amplían `FloorPlanEditorTool` (patrón de salas). El panel `WallPropertiesPanel` sustituye por contexto a Ajustes de planta (geometría, tamaño, tipo y acciones); el Slider de curvatura previsualiza y confirma una sola vez al soltar (o a los 300 ms). La pista de herramienta va abajo a la izquierda, librando la barra flotante y la fila de escala; leyenda y pista usan fondo opaco (`DsBgSolidTertiaryBrush`) para que el plano no se transparente. La leyenda de grosores (35/25/15/10/8 cm), el conmutador «Paredes» del menú de capas y la píldora «Plano CAD · opacidad · contraste» completan la superficie. No hay «Bézier libre» ni arcos en lados de sala |
| `RoomMergeDialog`, `RoomEditDialog` | `Dialogs/` | ORC-267: fusión de salas (sala base, nombre, código, categoría, responsable, notas y recuento de lo que se reasigna) y edición con `Code`/`Notes`. Fondo opaco `DsBgSolidBaseBrush` y `RpDialogScrollViewerStyle` |
| `MapLibreHost` | `Map/` | `WebView2` con MapLibre GL JS; comunicación solo por mensajes web |
| `DeviceFaceEditorCanvas`, `DeviceTemplateEditorDialog` | `Library/` | Editor de caras de plantillas |
| `OrganizationSwitcher`, `NamingSchemeSettingsPanel`, `ActivityFilterBar`, `CustomerCardPanel`, `ResourceTable`, diálogos de red/WLAN | `Shell/`, `Settings/`, `Activity/`, `Billing/`, `Resources/`, `Networks/` | Piezas de módulos |

**Render y hover (resumen; el detalle manda en ADR-002):**

- Cada chasis dibuja sus puertos como `SpriteVisual` de `Microsoft.UI.Composition` (Plan B, §7). El árbol de un rack de 42U pasa de unos 10.500 a unos 2.000 elementos XAML.
- El hover es hit-testing matemático `O(1)` en el `PointerMoved` del chasis. Las trazas se precalculan al abrir el rack: durante el hover no hay `await` ni llamadas a servicios.
- Un único `Popup` sin padre visual, con apertura a 0 ms y cierre diferido de 80 ms. Copia el tema del lienzo al abrirse.
- El zoom usa `ScrollViewer` (0,25 a 4), no `Viewbox`. Medición: `docs/perf/M2-11-medicion.md`. Enlace: [ADR-002](adr/ADR-002-render-y-hover.md).

## Interacción

### Teclado y atajos (los que hay en el código)

| Atajo | Dónde | Acción | Evidencia |
|---|---|---|---|
| Ctrl+K | Global | Enfoca la búsqueda y selecciona el texto | `MainWindow.xaml` |
| Ctrl+Shift+P o `>` | Global | Lista de acciones (paleta de comandos) | `MainWindow.xaml.cs`, `Core/CommandPalette/` |
| Esc | Búsqueda | Cierra el desplegable, luego limpia y devuelve el foco | `SearchEscape_Invoked` |
| Esc | Detalle de rack, tooltip, editor | Libera el puerto fijado / cancela el cableado | `RackDetailPage.xaml.cs`, `PortTooltipHost.cs`, `RackEditorPage.xaml.cs` |
| Ctrl+Z, Ctrl+Shift+Z / Ctrl+Y | Editor de planos | Deshacer / rehacer (pila transaccional) | `Core/Canvas/EditorShortcutMap.cs`, `PlanUndoRedoStack.cs` |
| Ctrl+C, Ctrl+V, Ctrl+D | Editor de planos | Copiar, pegar y duplicar salas | ídem |
| A, Espacio | Editor de planos | Herramienta Seleccionar, Mano (Espacio mantenido) | ídem |
| R, Supr, Retroceso, Intro, Esc | Editor de planos | Rotar rack, borrar, deshacer vértice, cerrar polígono, cancelar | `FloorPlanEditorPage.Shortcuts.cs`, capas |
| Alt | Editor de planos | Movimiento libre sin acople | `EditorShortcutMap` |

- **No hay** deshacer/rehacer global: solo el editor de planos lo tiene. El editor de rack y los diálogos CRUD no.
- `EditorKeyboardGuard` evita que los atajos actúen mientras se escribe en un campo.

### Foco y accesibilidad

| Aspecto | Estado |
|---|---|
| `AutomationProperties` | **Parcial.** Aparece en 58 archivos (los mayores: editor de planos, diálogos de dispositivo y sitio, asignación de puertos). El chip de usuario usa nombre fijo en español |
| Puertos del rack | **No verificado / no implementado.** Son sprites de composición sin elemento por puerto; no hay `AutomationPeer` propio (0 resultados) |
| Navegación por teclado a un puerto del rack | **No implementada.** El tooltip se abre con el puntero |
| Alto contraste | **Parcial.** Hay diccionario `HighContrast` de pinceles; `PortVisualFactory` y `PortAssignmentLayer` eligen paleta de contraste. No hay captura ni prueba |
| Foco visible | **No verificado.** Solo 21 referencias a `IsTabStop`/`FocusVisual`/`TabIndex`; se usa el foco por defecto de WinUI |
| Contraste de color AA | **No verificado.** No hay medición |
| Movimiento reducido | **No implementado / no verificado.** Sin referencias a `UISettings`/animaciones del sistema; el rack no anima el resaltado (ADR-002 §4) |
| Estados no solo por color | **Parcial.** El tooltip lleva texto de estado («Completa», avisos) y el pie de leyenda incluye «Cadena incompleta» con icono |
| Idioma | es-ES/en-US con `x:Uid`. `BillingPage` no está localizada |

## Disposición y revisión

- **Ventana inicial** (`MainWindow.ApplyInitialPlacement`, regla en `RackPulse.Core/Windowing/WindowPlacementPolicy.cs`): en un monitor mayor que Full HD (1920×1080) se abre centrada, con tamaño lógico 1360×860 escalado por los PPP y recortado al área de trabajo; en Full HD exacto o menor se abre maximizada. Barra de título alta con búsqueda integrada. Panel de navegación fijo de 276 px aprox., con pie de versión y usuario.
- **Tamaños de referencia:** 1440×900 lógicos (AutoVerify por defecto) y 1280×800 (modo compacto con `RACKPULSE_WINDOW_SIZE=1280x800`, `ORC-206`). Las mediciones M2-11 usaron 1440×930 a escala 125 %.
- **Detalle de rack:** 3 columnas enmarcadas con panel de traza lateral fijo (`ORC-206`); capturas `dark-rack-detail-3col*.png` y `light-rack-detail-3col*.png`.
- **Estados vacíos:** diseñados para Rosetas y Equipos (`D12`, `D14`). **[No verificado]** que el resto de listados tenga vacío, error y carga uniformes.

### Cómo se revisa visualmente

| Mecanismo | Qué es | Dónde |
|---|---|---|
| Capturas reales | 32 PNG (Dark y Light) de las pantallas principales, la mayoría de 1800×1163, desde el `.exe` Release | `docs/perf/screenshots/` |
| Galería de tooltips | 8 casos del mock («8 de 8 casos cargados») en Dark y Light. Sin entrada de navegación visible | `Views/Dev/TooltipGalleryPage` |
| AutoVerify | Recorre las páginas, hace comprobaciones y captura. Solo con `RACKPULSE_PERF=1` y `RACKPULSE_AUTO_VERIFY=1`. En ese modo no se registra el protocolo | `Diagnostics/AutoVerifyRunner*.cs`, `docs/perf/M2-11-autoverify.log` |
| Medición de rendimiento | `PerfProbe`, CSV por tema, informe | `docs/perf/M2-11-medicion.md` |

- **[Hecho]** Las capturas de `docs/perf/screenshots/` son de la revisión M2-11 (2026-11-28). No se regeneraron tras los bloques posteriores (P1–P3, UX, perf): pueden estar desfasadas. En una captura del detalle de rack, el pie muestra «v0.2 · M2».
- **[No verificado]** No hay pruebas de regresión visual automáticas (comparación de imágenes).

- **Vista y editor de planos unificados (ORC-252):** `PageKeys.FloorPlan` y `PageKeys.FloorPlanEditor` abren `FloorPlanEditorPage` (el visor `FloorPlanPage` se retiró); acepta `SiteId` (primera planta por nivel), `FloorId`, `RackId` o nada. Cabecera de dos filas (sitio + `BreadcrumbBar` + 5 iconos; pestañas de planta con la activa en pastilla `DsFillAccentDefaultBrush`, `+ Floor`, `+ Device`), panel izquierdo «DEVICE LIBRARY» y panel derecho «FLOOR SETTINGS» plegables con carriles de `DsSideRailWidth` (columnas, sin `SplitView`), barra flotante vertical, insignia «Saved» (`DsFillSystemSuccess*`) y cajón «DEVICES & CONNECTIONS» con `ListView` virtualizada y selección bidireccional. Ajustes de planta persistidos en `Floors.Code/Notes/PlanOpacity/PlanContrast` (migración `FloorSettings`; `UpdateFloorSettingsAsync`, `SetFloorPlanAppearanceAsync`). Contraste real del plano: `PlanImageContrast.Apply` (Core) fuera del hilo de UI con caché `(ruta, contraste)`; al 100 % se usa `BitmapImage`. Tokens nuevos en los 4 `ThemeDictionaries`: `RpPlanPin*`, `RpPlanConnection`, `RpPlanRoom*`, `RpNoteBackground`; métricas `DsSideRailWidth`, `DsLeftPaneWidth`, `DsRightPaneWidth`, `DsBottomDrawerHeight`.
- **Trampa conocida (ORC-252):** `BasedOn="{StaticResource DefaultExpanderStyle}"` no se resuelve desde los recursos de la aplicación (`Cannot find a Resource with the Name/Key DefaultExpanderStyle`), así que el `DsExpanderStyle` latente se retiró de `Themes/Controls.xaml` (junto con la métrica `DsExpanderHeaderHeight`, sin usos). El editor de planos usa `Expander` con propiedades locales y sin estilo con clave. Lo mismo para `DefaultListViewStyle`: no existe; `ListView` se usa sin `Style` y con `ItemContainerStyle`.
- **Pulido ORC-252:** las pestañas de planta se generan en código (`RebuildFloorTabs`: `DsAccentButtonStyle` con `DsPillCornerRadius` solo en la planta abierta, `DsSubtleButtonStyle` en el resto); el botón de plegar el panel derecho y «⋯» de la barra flotante son botones neutros (`DsIconButtonStyle`), el grupo secundario tras «⋯» sigue desplegado por defecto (la herramienta Mano debe verse) y la barra flotante reserva margen inferior y se desplaza en vertical si no cabe, para no tocar la fila de escala ni el cajón. El bloque «Selección» (chincheta o salas) va arriba del panel derecho, y opacidad / contraste siguen visibles (deshabilitados, con «Sin plano de fondo» debajo) cuando la planta no tiene plano. R gira la chincheta de la roseta seleccionada.

## Fuente de diseño

- `design/RackPulse.figcraft` (archivo de FigCraft, 904 KB): 64 pantallas aprobadas en GATE-00, 32 Dark (`D01`–`D32`) y 32 Light (`L01`–`L32`).
- `design/previews/`: 69 PNG. Portada y flujos (`00`–`02`), catálogo del `PortTraceTooltip` (`03`), componentes y tokens (`04`) y una captura por pantalla `D*`/`L*`.
- `design/source/`: scripts Python que generan el archivo (`gen.py`, `screens.py`, `mods.py`, `comp.py`…) y `RackPulse.variables.json`.
- **Dirección visual de las previsualizaciones:** fondo casi negro, tarjetas gris azulado, acento azul `#006FFF`, verde para enlace activo, ámbar para PoE y rojo para caídas. Se revisó `01-flujo-principal-dark.png`: 11 filas de flujo, de Locales a Pagos.
- **Relación con el código:** el diseño es la referencia de intención, no la fuente de valores. Los tokens viven en `Themes/*.xaml`. El código divergió del diseño en puntos conocidos: Billing y Pagos pasaron de maqueta a datos persistidos; el mapa solo usa teselas raster (`ORC-235`); se añadieron Organizaciones y editor de planos con undo/redo, que no están en las 64 pantallas. **[No verificado]** que el `.figcraft` se haya actualizado después de GATE-00.

## Mantenimiento

- Un cambio visual actualiza primero el diccionario de tema (`Colors.xaml` para color) y, si cambia una regla, este documento.
- Un color nuevo exige token en todos los diccionarios del tema (`Colors.xaml`: `Light`, `Dark`, `Default`, `HighContrast`). No añadir hex fuera de `Themes/`. Resolver las excepciones de la tabla cuando se toque `DevicePalettePanel`.
- Controles nuevos con muchos elementos repetidos: seguir ADR-002 (sin `UserControl` ni binding por elemento).
- Regenerar capturas de `docs/perf/screenshots/` y actualizar la sección «Cómo se revisa» al cerrar un bloque.
- Revisar las filas «no verificado» de accesibilidad cuando se haga una auditoría (por ejemplo con el skill `design:accessibility-review`).
