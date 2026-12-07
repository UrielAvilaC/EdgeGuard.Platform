namespace Dicom.Edge.Hub.Domain.Aggregates.Nodes;

/// <summary>
/// Qué le pasó a una asignación nodo–PACS tras una operación del agregado.
/// <see cref="None"/> permite que la aplicación no audite ni empuje configuración cuando
/// la operación no cambió nada (asignar algo ya asignado).
/// </summary>
public enum PacsAssignmentChange
{
    None,
    Created,
    Reactivated,
    Deactivated,
}

/// <summary>Un PACS que debe quedar asignado, con su intervalo de C-ECHO.</summary>
public sealed record PacsAssignmentTarget(string PacsId, int CEchoIntervalSeconds);

/// <summary>Un cambio efectivo producido por <see cref="Node.SyncPacs"/>.</summary>
public sealed record PacsAssignmentChangeRecord(string PacsId, PacsAssignmentChange Change);
