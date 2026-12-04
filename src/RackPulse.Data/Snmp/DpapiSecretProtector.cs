using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace RackPulse.Data.Snmp;

/// <summary>Protege secretos en reposo (la community SNMP). El texto protegido es Base64 y nunca contiene el secreto.</summary>
public interface ISecretProtector
{
    /// <summary>Cifra un secreto.</summary>
    /// <param name="plain">Texto plano.</param>
    /// <returns>Texto protegido (Base64).</returns>
    string Protect(string plain);

    /// <summary>Descifra un secreto.</summary>
    /// <param name="protectedText">Texto protegido.</param>
    /// <returns>Texto plano.</returns>
    string Unprotect(string protectedText);
}

/// <summary>
/// DPAPI con el ámbito del usuario actual (<c>crypt32!CryptProtectData</c>/<c>CryptUnprotectData</c> por <c>DllImport</c>: sin paquetes
/// NuGet ni código inseguro). Un blob solo se descifra con la misma cuenta de Windows.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiSecretProtector : ISecretProtector
{
    private const int UiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RackPulse.Snmp.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, ref DataBlob dataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr handle);

    /// <inheritdoc />
    public string Protect(string plain)
    {
        ArgumentNullException.ThrowIfNull(plain);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI solo está disponible en Windows.");
        return Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(plain), protect: true));
    }

    /// <inheritdoc />
    public string Unprotect(string protectedText)
    {
        ArgumentNullException.ThrowIfNull(protectedText);
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("DPAPI solo está disponible en Windows.");
        byte[] blob;
        try { blob = Convert.FromBase64String(protectedText); }
        catch (FormatException) { throw new InvalidOperationException("La community guardada no es válida."); }
        return Encoding.UTF8.GetString(Transform(blob, protect: false));
    }

    private static byte[] Transform(byte[] input, bool protect)
    {
        var inPtr = Marshal.AllocHGlobal(Math.Max(1, input.Length));
        var entPtr = Marshal.AllocHGlobal(Entropy.Length);
        var output = new DataBlob();
        try
        {
            Marshal.Copy(input, 0, inPtr, input.Length);
            Marshal.Copy(Entropy, 0, entPtr, Entropy.Length);
            var blobIn = new DataBlob { Size = input.Length, Data = inPtr };
            var blobEnt = new DataBlob { Size = Entropy.Length, Data = entPtr };
            var ok = protect
                ? CryptProtectData(ref blobIn, null, ref blobEnt, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output)
                : CryptUnprotectData(ref blobIn, IntPtr.Zero, ref blobEnt, IntPtr.Zero, IntPtr.Zero, UiForbidden, ref output);
            if (!ok) throw new InvalidOperationException(protect ? "No se pudo proteger la community." : "No se pudo descifrar la community (¿otra cuenta de Windows?).");
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(entPtr);
            if (output.Data != IntPtr.Zero) LocalFree(output.Data);
        }
    }
}

/// <summary>Protector para plataformas sin DPAPI: no guarda ni lee secretos.</summary>
public sealed class UnsupportedSecretProtector : ISecretProtector
{
    /// <inheritdoc />
    public string Protect(string plain) => throw new PlatformNotSupportedException("No hay protección de secretos en esta plataforma.");

    /// <inheritdoc />
    public string Unprotect(string protectedText) => throw new PlatformNotSupportedException("No hay protección de secretos en esta plataforma.");
}
