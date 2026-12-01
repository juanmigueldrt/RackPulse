---
name: winui-xaml
origen: construcción del tema y los iconos (ORC-157, ORC-158), 2026-11-28
evidencia: error `WMC0011: Unknown member 'Resources' on element 'Style'` al compilar; iconos verificados con captura de pantalla
ultima_verificacion: 2026-11-28
invalidar_cuando: cambie la versión mayor de Windows App SDK (hoy 2.7.0)
---

# XAML de WinUI: trampas conocidas

- **`Style.Resources` no existe en WinUI.** Es sintaxis de WPF. Para cambiar los estados de un control, sobrescribe los recursos de tema del control (por ejemplo `AccentButtonBackground`, `AccentButtonBackgroundPointerOver`) dentro de los `ThemeDictionaries`.
- **Geometrías compartidas:** una `Geometry` declarada como recurso no se puede usar en varios elementos. Los iconos se guardan como `x:String` y se usan con `<PathIcon Data="{StaticResource RpIconRack}"/>`.
- **Errores en tiempo de ejecución:** una clave de recurso inexistente o un dato de geometría mal escrito no fallan al compilar. Fallan al cargar la página. Hay que abrir la pantalla para comprobarlo.
- **Colores:** usa `{ThemeResource Rp...Brush}`, no `StaticResource`, para que el cambio Dark/Light en caliente funcione.
- **`VerticalAlignment="Baseline"` no existe** en WinUI.
