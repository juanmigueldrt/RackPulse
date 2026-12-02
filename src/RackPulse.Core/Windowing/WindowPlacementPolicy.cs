namespace RackPulse.Core.Windowing;

/// <summary>Cómo se coloca la ventana principal al arrancar.</summary>
public enum InitialWindowPlacement
{
    /// <summary>Ventana maximizada (ocupa el área de trabajo del monitor).</summary>
    Maximized,

    /// <summary>Ventana con su tamaño propio, centrada en el área de trabajo.</summary>
    Centered,
}

/// <summary>Tamaño en píxeles físicos.</summary>
/// <param name="Width">Ancho.</param>
/// <param name="Height">Alto.</param>
public readonly record struct PixelSize(int Width, int Height);

/// <summary>
/// Regla de colocación inicial de la ventana según la resolución física del monitor. Sin dependencias de Windows
/// para poder probarla: la ventana aplica el resultado.
/// </summary>
public static class WindowPlacementPolicy
{
    /// <summary>Ancho de referencia Full HD.</summary>
    public const int FullHdWidth = 1920;

    /// <summary>Alto de referencia Full HD.</summary>
    public const int FullHdHeight = 1080;

    /// <summary>
    /// Un monitor mayor que Full HD (más ancho o más alto, sin ser menor en la otra dimensión) abre la ventana
    /// centrada; Full HD exacto o cualquier monitor menor la abre maximizada.
    /// </summary>
    /// <param name="screenWidth">Ancho físico del monitor en píxeles.</param>
    /// <param name="screenHeight">Alto físico del monitor en píxeles.</param>
    /// <returns>La colocación inicial.</returns>
    public static InitialWindowPlacement Decide(int screenWidth, int screenHeight)
    {
        var atLeastFullHd = screenWidth >= FullHdWidth && screenHeight >= FullHdHeight;
        var largerThanFullHd = screenWidth > FullHdWidth || screenHeight > FullHdHeight;
        return atLeastFullHd && largerThanFullHd ? InitialWindowPlacement.Centered : InitialWindowPlacement.Maximized;
    }

    /// <summary>Recorta el tamaño deseado al área de trabajo disponible.</summary>
    /// <param name="desiredWidth">Ancho deseado en píxeles físicos.</param>
    /// <param name="desiredHeight">Alto deseado en píxeles físicos.</param>
    /// <param name="workWidth">Ancho del área de trabajo.</param>
    /// <param name="workHeight">Alto del área de trabajo.</param>
    /// <returns>El tamaño que cabe en el área de trabajo.</returns>
    public static PixelSize FitCentered(int desiredWidth, int desiredHeight, int workWidth, int workHeight) =>
        new(Math.Max(1, Math.Min(desiredWidth, workWidth)), Math.Max(1, Math.Min(desiredHeight, workHeight)));
}
