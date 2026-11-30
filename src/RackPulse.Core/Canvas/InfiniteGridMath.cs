namespace RackPulse.Core.Canvas;

/// <summary>
/// Rejilla adaptativa calculada para un viewport (ORC-233). Pasos en mundo (px de plano) y en pantalla, offsets de
/// pantalla en <c>[0, paso)</c> que alinean la rejilla con el origen de mundo <c>(0,0)</c>, y la opacidad relativa de la
/// rejilla menor (se desvanece al acercarse al tamaño mínimo legible).
/// </summary>
/// <param name="MinorStepWorld">Paso menor en px de mundo.</param>
/// <param name="MajorStepWorld">Paso mayor en px de mundo (<c>MinorStepWorld · majorEvery</c>).</param>
/// <param name="MinorStepScreen">Paso menor en px de pantalla.</param>
/// <param name="MajorStepScreen">Paso mayor en px de pantalla.</param>
/// <param name="MinorOffsetX">Offset X (pantalla) de la primera línea menor, en <c>[0, MinorStepScreen)</c>.</param>
/// <param name="MinorOffsetY">Offset Y (pantalla) de la primera línea menor, en <c>[0, MinorStepScreen)</c>.</param>
/// <param name="MajorOffsetX">Offset X (pantalla) de la primera línea mayor, en <c>[0, MajorStepScreen)</c>.</param>
/// <param name="MajorOffsetY">Offset Y (pantalla) de la primera línea mayor, en <c>[0, MajorStepScreen)</c>.</param>
/// <param name="MinorOpacityFactor">Factor <c>[0, 1]</c> de opacidad de la rejilla menor.</param>
/// <param name="Level">Nivel de subdivisión (<c>MinorStepWorld = base · majorEvery^Level</c>).</param>
public readonly record struct InfiniteGridSpec(
    double MinorStepWorld, double MajorStepWorld,
    double MinorStepScreen, double MajorStepScreen,
    double MinorOffsetX, double MinorOffsetY,
    double MajorOffsetX, double MajorOffsetY,
    double MinorOpacityFactor,
    int Level);

/// <summary>
/// Matemática pura de la rejilla infinita adaptativa (ORC-233). Misma convención que <see cref="InfiniteCanvasMath"/>:
/// <c>screen = world · zoom + pan</c>, de modo que el origen de mundo cae en <c>(PanX, PanY)</c> de pantalla.
/// Nunca lanza excepciones: entradas no finitas o no positivas se sustituyen por valores por defecto.
/// </summary>
public static class InfiniteGridMath
{
    /// <summary>Paso base por defecto en px de mundo.</summary>
    public const double DefaultBaseStepWorld = 20;

    /// <summary>Cada cuántas líneas menores hay una mayor, por defecto.</summary>
    public const int DefaultMajorEvery = 5;

    /// <summary>Separación mínima por defecto (px de pantalla) entre líneas menores.</summary>
    public const double DefaultMinMinorScreenPx = 8;

    /// <summary>Nivel mínimo de subdivisión.</summary>
    public const int MinLevel = -2;

    /// <summary>Nivel máximo de subdivisión.</summary>
    public const int MaxLevel = 8;

    /// <summary>Calcula la rejilla para el viewport.</summary>
    /// <param name="viewport">Vista actual (<c>screen = world · Zoom + Pan</c>).</param>
    /// <param name="baseStepWorld">Paso base en px de mundo (no válido → <see cref="DefaultBaseStepWorld"/>).</param>
    /// <param name="majorEvery">Líneas menores por mayor (&lt; 2 → <see cref="DefaultMajorEvery"/>).</param>
    /// <param name="minMinorScreenPx">Separación mínima en pantalla (no válida → <see cref="DefaultMinMinorScreenPx"/>).</param>
    /// <returns>Especificación de la rejilla.</returns>
    public static InfiniteGridSpec Compute(
        CanvasViewport viewport,
        double baseStepWorld,
        int majorEvery = DefaultMajorEvery,
        double minMinorScreenPx = DefaultMinMinorScreenPx)
    {
        double baseStep = double.IsFinite(baseStepWorld) && baseStepWorld > 0 ? baseStepWorld : DefaultBaseStepWorld;
        int every = majorEvery < 2 ? DefaultMajorEvery : majorEvery;
        double minPx = double.IsFinite(minMinorScreenPx) && minMinorScreenPx > 0 ? minMinorScreenPx : DefaultMinMinorScreenPx;
        double zoom = double.IsFinite(viewport.Zoom) && viewport.Zoom > 0 ? viewport.Zoom : 1.0;
        double panX = double.IsFinite(viewport.PanX) ? viewport.PanX : 0.0;
        double panY = double.IsFinite(viewport.PanY) ? viewport.PanY : 0.0;

        double raw = Math.Ceiling(Math.Log(minPx / (baseStep * zoom)) / Math.Log(every));
        int level = double.IsNaN(raw)
            ? 0
            : (int)Math.Clamp(raw, MinLevel, MaxLevel);

        double minorWorld = baseStep * Math.Pow(every, level);
        double majorWorld = minorWorld * every;
        double minorScreen = minorWorld * zoom;
        double majorScreen = majorWorld * zoom;

        double opacity = Math.Clamp((minorScreen - minPx) / minPx, 0, 1);
        if (double.IsNaN(opacity)) opacity = 0;

        // El origen de mundo (0,0) cae en (panX, panY) de pantalla: las líneas quedan en panX + k·paso.
        return new InfiniteGridSpec(
            minorWorld, majorWorld,
            minorScreen, majorScreen,
            PositiveMod(panX, minorScreen), PositiveMod(panY, minorScreen),
            PositiveMod(panX, majorScreen), PositiveMod(panY, majorScreen),
            opacity,
            level);
    }

    /// <summary>Paso base a partir de la escala del plano: 1 m si es ≥ 8 px, si no <see cref="DefaultBaseStepWorld"/>.</summary>
    /// <param name="pxPerMeter">Escala en px por metro.</param>
    /// <returns>Paso base en px de mundo.</returns>
    public static double BaseStepFor(double pxPerMeter) =>
        double.IsFinite(pxPerMeter) && pxPerMeter >= 8 ? pxPerMeter : DefaultBaseStepWorld;

    /// <summary>Módulo positivo: resultado en <c>[0, modulus)</c>. Entradas no finitas o módulo ≤ 0 → 0.</summary>
    /// <param name="value">Valor.</param>
    /// <param name="modulus">Módulo (&gt; 0).</param>
    /// <returns>Resto no negativo.</returns>
    public static double PositiveMod(double value, double modulus)
    {
        if (!double.IsFinite(value) || !double.IsFinite(modulus) || modulus <= 0) return 0.0;
        double r = value % modulus;
        if (r < 0) r += modulus;
        // Por redondeo, r + modulus puede igualar exactamente modulus.
        return r >= modulus ? 0.0 : r;
    }
}
