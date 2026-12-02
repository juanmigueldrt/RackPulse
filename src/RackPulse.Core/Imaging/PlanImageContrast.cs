namespace RackPulse.Core.Imaging;

/// <summary>Contraste del plano de fondo sobre píxeles BGRA8 (ORC-252). Función pura, sin dependencias de UI.</summary>
public static class PlanImageContrast
{
    /// <summary>Aplica <c>c' = clamp((c − 128)·k + 128, 0, 255)</c> a B, G y R; el alfa no cambia.</summary>
    /// <param name="bgraPixels">Píxeles BGRA8 (4 bytes por píxel); se modifican en sitio.</param>
    /// <param name="contrast">Factor k (1 = sin cambios).</param>
    public static void Apply(Span<byte> bgraPixels, double contrast)
    {
        if (!double.IsFinite(contrast) || contrast == 1.0) return;
        Span<byte> lut = stackalloc byte[256];
        for (var i = 0; i < 256; i++)
            lut[i] = (byte)Math.Clamp(Math.Round((i - 128) * contrast + 128), 0, 255);
        for (var p = 0; p + 3 < bgraPixels.Length; p += 4)
        {
            bgraPixels[p] = lut[bgraPixels[p]];
            bgraPixels[p + 1] = lut[bgraPixels[p + 1]];
            bgraPixels[p + 2] = lut[bgraPixels[p + 2]];
        }
    }
}
