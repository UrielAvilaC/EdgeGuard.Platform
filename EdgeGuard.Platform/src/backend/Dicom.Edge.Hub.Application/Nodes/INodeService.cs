using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Domain.Aggregates.Nodes;

namespace Dicom.Edge.Hub.Application.Nodes;

/// <summary>
/// Application service for Node aggregate write operations.
/// Encapsulates entity creation, state transitions, and persistence.
/// Read operations remain at the controller-repository level (services handle writes only).
/// </summary>
public interface INodeService
{
    /// <summary>Creates a new node from the request DTO and persists it.</summary>
    Task<Node> CreateAsync(CreateNodeRequest request, CancellationToken ct = default);

    /// <summary>Updates node metadata. Returns false if the node was not found.</summary>
    Task<bool> UpdateAsync(string id, UpdateNodeRequest request, CancellationToken ct = default);

    /// <summary>Enables a node. Returns false if the node was not found.</summary>
    Task<bool> EnableAsync(string id, CancellationToken ct = default);

    /// <summary>Disables a node. Returns false if the node was not found.</summary>
    Task<bool> DisableAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Retira el nodo del catálogo conservando su fila y todo lo que cuelga de él.
    ///
    /// <para>Es borrado lógico y tiene que serlo: los estudios guardan de qué nodo
    /// llegaron (<c>Study.SourceNodeId</c>), y lo mismo la telemetría, los chequeos de
    /// salud y la auditoría. Nada de eso es clave foránea, así que un borrado físico no
    /// daría error — dejaría el historial clínico apuntando a un nodo inexistente.</para>
    ///
    /// <para>Distinto de <see cref="DisableAsync"/>: deshabilitar deja el nodo a la vista
    /// y es reversible desde la pantalla; eliminar lo saca del catálogo.</para>
    /// </summary>
    Task<bool> DeleteAsync(string id, CancellationToken ct = default);

    /// <summary>
    /// Asigna un PACS al nodo, reactivando la asignación anterior si la hubo. Idempotente:
    /// si ya está activa devuelve <see cref="PacsAssignmentOutcome.Ok"/> sin auditar ni empujar.
    /// </summary>
    /// <remarks>
    /// Una escritura concurrente sobre el mismo nodo hace que el guardado lance la
    /// excepción de concurrencia del proveedor; el controlador la traduce a 409.
    /// </remarks>
    Task<PacsAssignmentOutcome> AssignPacsAsync(
        string nodeId, string pacsId, AssignPacsRequest request, AuditActor actor, CancellationToken ct = default);

    /// <summary>
    /// Desvincula un PACS del nodo. <see cref="PacsAssignmentOutcome.InvalidPacs"/> si no
    /// estaba asignado.
    /// </summary>
    Task<PacsAssignmentOutcome> UnassignPacsAsync(
        string nodeId, string pacsId, AuditActor actor, CancellationToken ct = default);

    /// <summary>
    /// Deja asignados manualmente exactamente los PACS pedidos, en una sola transacción y
    /// con un solo push al nodo. Si algún PACS no existe, no aplica nada.
    /// </summary>
    Task<PacsAssignmentOutcome> SyncPacsAsync(
        string nodeId, SyncNodePacsRequest request, AuditActor actor, CancellationToken ct = default);
}
