using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Entrada del registro de actividad (auditoría).</summary>
public class ActivityEntryEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="ActivityEntryId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Fecha y hora (se guarda como entero ordenable con el desfase incluido).</summary>
    public DateTimeOffset At { get; set; }

    /// <summary>Gravedad.</summary>
    public ActivitySeverity Severity { get; set; }

    /// <summary>Categoría.</summary>
    public ActivityCategory Category { get; set; }

    /// <summary>Usuario, o nulo (se anula si se borra el usuario).</summary>
    public Guid? UserId { get; set; }

    /// <summary>Nombre del usuario (copia; se conserva aunque se borre el usuario).</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>Mensaje.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>Recurso afectado, o nulo.</summary>
    public string? Target { get; set; }

    /// <summary>Usuario.</summary>
    public UserEntity? User { get; set; }
}
