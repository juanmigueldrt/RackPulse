using RackPulse.Contracts;
using Windows.Foundation;

namespace RackPulse.App.Controls.Rack;

/// <summary>
/// Clic secundario (botón derecho, pulsación larga o tecla de menú) sobre un chasis del rack (ORC-198). El puerto se
/// resuelve con el hit-testing O(1) del Plan B (<c>ChassisBase.HitTestPort</c>); es nulo si el clic cayó fuera de un puerto.
/// </summary>
/// <param name="DeviceId">Equipo bajo el puntero.</param>
/// <param name="PortId">Puerto bajo el puntero, o nulo.</param>
/// <param name="Position">Posición del clic en coordenadas del <see cref="RackCanvas"/>.</param>
public sealed record RackContextRequestedEventArgs(DeviceId DeviceId, PortId? PortId, Point Position);
