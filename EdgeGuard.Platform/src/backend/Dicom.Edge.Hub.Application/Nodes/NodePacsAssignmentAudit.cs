using System.Text.Json;
using Dicom.Edge.Hub.Domain.Aggregates.Audit;
using Dicom.Edge.Hub.Domain.Aggregates.Nodes;
using Dicom.Edge.Hub.Domain.Aggregates.Pacs;

namespace Dicom.Edge.Hub.Application.Nodes;

/// <summary>
/// Quién hizo un cambio, para la auditoría. Lo arma el controlador con los claims y el
/// correlation id de la petición; los procesos internos usan <see cref="System"/>.
/// </summary>
public sealed record AuditActor(string? UserId, string? UserName, string? CorrelationId)
{
    public static AuditActor System { get; } = new(null, "system", null);
}

/// <summary>Resultado de una operación sobre las asignaciones PACS de un nodo.</summary>
public enum PacsAssignmentOutcome
{
    Ok,
    NodeNotFound,

    /// <summary>Algún PACS pedido no existe o está eliminado. No se aplicó nada.</summary>
    InvalidPacs,
}

/// <summary>
/// Construye el registro de auditoría de un cambio de asignación nodo–PACS.
/// </summary>
/// <remarks>
/// Se escribe de forma explícita en la misma unidad de trabajo que el cambio, y no a
/// través del handler genérico de eventos de dominio: ese handler agrega la entrada a un
/// contexto que nadie guarda, y su registro tampoco llevaría nodo, PACS ni usuario.
/// <para>El snapshot del PACS (nombre, AE, host y puerto) es lo que permite reconstruir
/// después qué estuvo asignado a qué nodo aunque el PACS se renombre o se elimine. Son
/// datos de infraestructura, no de pacientes.</para>
/// </remarks>
public static class NodePacsAssignmentAudit
{
    public static HubAuditLog Create(
        string nodeId,
        NodePacsAssignment assignment,
        PacsServer? pacs,
        PacsAssignmentChange change,
        AuditActor actor,
        string? reason = null)
    {
        var action = change switch
        {
            PacsAssignmentChange.Created     => "PACS asignado",
            PacsAssignmentChange.Reactivated => "PACS reasignado",
            PacsAssignmentChange.Deactivated => "PACS desvinculado",
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Sin cambio no se audita."),
        };

        var details = JsonSerializer.Serialize(new
        {
            nodeId,
            pacsId = assignment.PacsId,
            pacsName = pacs?.Name,
            aeTitle = pacs?.AeTitle.Value,
            host = pacs?.HostName,
            port = pacs?.Port,
            inheritedFromHub = assignment.InheritedFromHub,
            cEchoIntervalSeconds = assignment.CEchoIntervalSeconds,
            reason,
        });

        return HubAuditLog.Create(
            AuditEventType.NodePacsAssignmentChanged,
            action,
            userId: actor.UserId,
            userName: actor.UserName,
            correlationId: actor.CorrelationId,
            entityId: assignment.Id,
            entityType: "NodePacsAssignment",
            details: details);
    }
}
