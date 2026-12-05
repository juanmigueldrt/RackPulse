namespace RackPulse.Core.Canvas;

/// <summary>Atajo de teclado del editor de planos (ORC-238).</summary>
public enum EditorShortcut
{
    /// <summary>Ningún atajo.</summary>
    None,

    /// <summary>Herramienta Mano (Espacio).</summary>
    HandTool,

    /// <summary>Herramienta Seleccionar (A).</summary>
    SelectTool,

    /// <summary>Herramienta Pared recta (W).</summary>
    WallTool,

    /// <summary>Herramienta Pared curva (C, sin Ctrl).</summary>
    ArcWallTool,

    /// <summary>Deshacer (Ctrl+Z).</summary>
    Undo,

    /// <summary>Rehacer (Ctrl+Shift+Z o Ctrl+Y).</summary>
    Redo,

    /// <summary>Duplicar (Ctrl+D).</summary>
    Duplicate,

    /// <summary>Copiar (Ctrl+C).</summary>
    Copy,

    /// <summary>Pegar (Ctrl+V).</summary>
    Paste,
}

/// <summary>
/// Mapa puro (sin dependencias de <c>Windows.System</c>) de teclas virtuales y modificadores a atajos del editor de
/// planos (ORC-238). Alt siempre anula el atajo (Alt se reserva para el movimiento libre sin acople).
/// </summary>
public static class EditorShortcutMap
{
    /// <summary>Tecla virtual «Espacio».</summary>
    public const int VkSpace = 0x20;

    /// <summary>Tecla virtual «A».</summary>
    public const int VkA = 0x41;

    /// <summary>Tecla virtual «C».</summary>
    public const int VkC = 0x43;

    /// <summary>Tecla virtual «D».</summary>
    public const int VkD = 0x44;

    /// <summary>Tecla virtual «V».</summary>
    public const int VkV = 0x56;

    /// <summary>Tecla virtual «W».</summary>
    public const int VkW = 0x57;

    /// <summary>Tecla virtual «Y».</summary>
    public const int VkY = 0x59;

    /// <summary>Tecla virtual «Z».</summary>
    public const int VkZ = 0x5A;

    /// <summary>Resuelve el atajo de una pulsación.</summary>
    /// <param name="virtualKey">Código de tecla virtual (Win32).</param>
    /// <param name="ctrl">Ctrl pulsado.</param>
    /// <param name="shift">Mayús pulsado.</param>
    /// <param name="alt">Alt pulsado.</param>
    /// <returns>El atajo, o <see cref="EditorShortcut.None"/>.</returns>
    public static EditorShortcut Resolve(int virtualKey, bool ctrl, bool shift, bool alt)
    {
        if (alt) return EditorShortcut.None;
        if (ctrl)
        {
            return (virtualKey, shift) switch
            {
                (VkZ, false) => EditorShortcut.Undo,
                (VkZ, true) => EditorShortcut.Redo,
                (VkY, false) => EditorShortcut.Redo,
                (VkD, false) => EditorShortcut.Duplicate,
                (VkC, false) => EditorShortcut.Copy,
                (VkV, false) => EditorShortcut.Paste,
                _ => EditorShortcut.None,
            };
        }

        if (shift) return EditorShortcut.None;
        return virtualKey switch
        {
            VkA => EditorShortcut.SelectTool,
            VkW => EditorShortcut.WallTool,
            VkC => EditorShortcut.ArcWallTool,
            VkSpace => EditorShortcut.HandTool,
            _ => EditorShortcut.None,
        };
    }
}
