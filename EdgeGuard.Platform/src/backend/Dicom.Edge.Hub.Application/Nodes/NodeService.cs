using Dicom.Edge.Abstractions.Persistence;
using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Domain.Aggregates.Audit;
using Dicom.Edge.Hub.Domain.Aggregates.Nodes;
using Dicom.Edge.Hub.Domain.Aggregates.Pacs;
using Dicom.Edge.Hub.Domain.ValueObjects;
using Dicom.Edge.Contracts.Configuration;
using Dicom.Edge.Hub.Application.NodeConfiguration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Dicom.Edge.Hub.Application.Nodes;

/// <summary>
/// Application service for Node write operations.
/// Delegates entity creation to the domain factory and manages persistence via UoW.
/// </summary>
public sealed class NodeService(
    INodeRepository nodeRepository,
    IPacsServerRepository pacsRepository,
    INodeConfigurationService configService,
    INodeOutbox nodeOutbox,
    IOptions<NodePushOptions> pushOptions,
    IServiceScopeFactory scopeFactory,
    IUnitOfWork unitOfWork,
    IHubAuditLogRepository auditRepository,
    ILogger<NodeService> logger) : INodeService
{
    public async Task<Node> CreateAsync(CreateNodeRequest request, CancellationToken ct = default)
    {
        var node = Node.Create(
            request.Name,
            AeTitle.Create(request.AeTitle),
            request.IpAddress,
            request.Port,
            request.ApiEndpoint,
            request.Location,
            request.FacilityName,
            request.HealthCheckIntervalSeconds,
            // Un alta sin cuota es "no lo decidí", no "sin límite": el formulario de alta
            // no obliga a llenarlo. Vaciarlo más tarde, desde la pantalla del nodo, sí
            // significa sin límite — ese camino es SetStorageLimit.
            request.StorageLimitMb ?? SharedNodeSettingDefaults.DefaultStorageLimitMb);

        await nodeRepository.AddAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        // El perfil nace con el AE que dio el operador, igual que en el alta por registro.
        // Sin esto el alta manual dejaba el nodo divergente desde el primer segundo: la
        // ficha mostraba el AE escrito, pero dicom.ae_title —que es el que gobierna la
        // asociación DICOM— se sembraba después con el genérico "EDGE_NODE", y el primer
        // push de configuración se lo imponía al nodo.
        await configService.InitializeNodeDefaultsAsync(
            node.Id,
            new Dictionary<string, string>
            {
                [SharedNodeSettingKeys.Dicom.AeTitle] = request.AeTitle
            },
            ct);

        logger.LogInformation("Node created: {NodeId} {Name} AE={AeTitle}",
            node.Id, node.Name, request.AeTitle);
        return node;
    }

    public async Task<bool> UpdateAsync(string id, UpdateNodeRequest request, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetByIdAsync(id, ct);
        if (node is null) return false;

        node.UpdateConfiguration(
            request.Location,
            request.FacilityName,
            request.TimeZone,
            version: null,
            request.HealthCheckIntervalSeconds);

        // Va aparte porque el formulario envía siempre el estado completo: aquí
        // null significa "sin límite", no "no cambiar".
        node.SetStorageLimit(request.StorageLimitMb);

        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation("Node updated: {NodeId}", id);
        return true;
    }

    public async Task<bool> EnableAsync(string id, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetByIdAsync(id, ct);
        if (node is null) return false;

        node.Enable();
        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation("Node enabled: {NodeId}", id);
        return true;
    }

    public async Task<bool> DisableAsync(string id, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetByIdAsync(id, ct);
        if (node is null) return false;

        node.Disable();
        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation("Node disabled: {NodeId}", id);
        return true;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetByIdAsync(id, ct);
        if (node is null) return false;

        node.SoftDelete();
        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        // A partir de aquí el nodo deja de existir para el resto del Hub: el filtro global
        // lo excluye de los listados, del ruteo HL7 y de la validación de su API key, así
        // que si siguiera encendido dejaría de poder entregar estudios. Se registra el AE
        // porque es el dato que hay que mirar si alguien lo da de alta otra vez.
        logger.LogInformation(
            "Node soft-deleted: {NodeId} {Name} (AE {AeTitle}) — its history is preserved",
            node.Id, node.Name, node.AeTitle.Value);

        return true;
    }

    public async Task<PacsAssignmentOutcome> AssignPacsAsync(
        string nodeId, string pacsId, AssignPacsRequest request, AuditActor actor, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetWithPacsAssignmentsAsync(nodeId, ct);
        if (node is null) return PacsAssignmentOutcome.NodeNotFound;

        var pacs = await pacsRepository.GetByIdAsync(pacsId, ct);
        if (pacs is null) return PacsAssignmentOutcome.InvalidPacs;

        var cambio = node.AssignPacs(pacsId, inheritedFromHub: false, request.CEchoIntervalSeconds);

        // Asignar algo ya asignado es idempotente: sin cambio no hay auditoría ni push.
        if (cambio == PacsAssignmentChange.None) return PacsAssignmentOutcome.Ok;

        await AuditAsync(node, [new PacsAssignmentChangeRecord(pacsId, cambio)], [pacs], actor, ct);
        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation("PACS {PacsId} {Change} on node {NodeId}", pacsId, cambio, nodeId);
        await EnqueueAssignmentPushAsync(node, ct);
        return PacsAssignmentOutcome.Ok;
    }

    public async Task<PacsAssignmentOutcome> UnassignPacsAsync(
        string nodeId, string pacsId, AuditActor actor, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetWithPacsAssignmentsAsync(nodeId, ct);
        if (node is null) return PacsAssignmentOutcome.NodeNotFound;

        if (!node.UnassignPacs(pacsId)) return PacsAssignmentOutcome.InvalidPacs;

        // El PACS puede estar eliminado: la auditoría guarda el id aunque no haya snapshot.
        var pacs = await pacsRepository.GetByIdAsync(pacsId, ct);
        await AuditAsync(node, [new PacsAssignmentChangeRecord(pacsId, PacsAssignmentChange.Deactivated)],
            pacs is null ? [] : [pacs], actor, ct);
        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation("PACS {PacsId} unassigned from node {NodeId}", pacsId, nodeId);
        await EnqueueAssignmentPushAsync(node, ct);
        return PacsAssignmentOutcome.Ok;
    }

    public async Task<PacsAssignmentOutcome> SyncPacsAsync(
        string nodeId, SyncNodePacsRequest request, AuditActor actor, CancellationToken ct = default)
    {
        var node = await nodeRepository.GetWithPacsAssignmentsAsync(nodeId, ct);
        if (node is null) return PacsAssignmentOutcome.NodeNotFound;

        // Se valida todo antes de tocar el agregado: un PACS inexistente rechaza el
        // guardado entero en vez de dejar el nodo a medias, que es justo lo que se corrige.
        var catalogo = (await pacsRepository.GetAllAsync(ct)).ToDictionary(p => p.Id);
        if (request.Assignments.Any(a => !catalogo.ContainsKey(a.PacsId)))
            return PacsAssignmentOutcome.InvalidPacs;

        var cambios = node.SyncPacs(request.Assignments
            .Select(a => new PacsAssignmentTarget(a.PacsId, a.CEchoIntervalSeconds))
            .ToList());

        if (cambios.Count == 0) return PacsAssignmentOutcome.Ok;

        await AuditAsync(node, cambios, catalogo.Values, actor, ct);
        await nodeRepository.UpdateAsync(node, ct);
        await unitOfWork.SaveChangesAsync(ct);

        logger.LogInformation(
            "PACS assignments synced on node {NodeId}: {Changes} change(s)", nodeId, cambios.Count);
        await EnqueueAssignmentPushAsync(node, ct);
        return PacsAssignmentOutcome.Ok;
    }

    private async Task AuditAsync(
        Node node,
        IEnumerable<PacsAssignmentChangeRecord> cambios,
        IEnumerable<PacsServer> catalogo,
        AuditActor actor,
        CancellationToken ct)
    {
        var porId = catalogo.ToDictionary(p => p.Id);
        foreach (var cambio in cambios)
        {
            var asignacion = node.FindLatestPacsAssignment(cambio.PacsId);
            if (asignacion is null) continue;

            await auditRepository.AddAsync(NodePacsAssignmentAudit.Create(
                node.Id, asignacion, porId.GetValueOrDefault(cambio.PacsId), cambio.Change, actor), ct);
        }
    }

    /// <summary>
    /// Push config (settings) + PACS destinations, una sola vez por operación. P1-1: when
    /// async push is enabled (default), enqueue so the dispatcher handles it off the request
    /// path and reports status via SignalR; otherwise fall back to the legacy
    /// fire-and-forget helpers.
    /// </summary>
    private async Task EnqueueAssignmentPushAsync(Node node, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(node.ApiEndpoint)) return;

        if (pushOptions.Value.Async)
        {
            await nodeOutbox.EnqueueAsync(node.Id, NodePushKind.Config, ct);
            await nodeOutbox.EnqueueAsync(node.Id, NodePushKind.Pacs, ct);
        }
        else
        {
            _ = PushConfigInNewScopeAsync(node.Id);
            _ = PushPacsInNewScopeAsync(node.Id);
        }
    }

    /// <summary>
    /// Runs the config push in a brand-new DI scope so it gets its own DbContext.
    /// This avoids 'The reader is closed' when the request scope is disposed while
    /// the fire-and-forget task is still executing EF queries.
    /// Uses <see cref="CancellationToken.None"/> so the push is never cancelled
    /// by the HTTP request's CancellationToken.
    /// </summary>
    private async Task PushConfigInNewScopeAsync(string nodeId)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var push = scope.ServiceProvider.GetRequiredService<INodeConfigPushService>();
            var result = await push.PushConfigAsync(nodeId, CancellationToken.None);

            if (!result.Success)
                logger.LogWarning(
                    "Config push to node {NodeId} failed: {Error} — node will sync on next pull cycle",
                    nodeId, result.Error);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "Config push to node {NodeId} threw an exception — node will sync on next pull cycle",
                nodeId);
        }
    }

    private async Task PushPacsInNewScopeAsync(string nodeId)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var push = scope.ServiceProvider.GetRequiredService<INodePacsDestinationPushService>();
            var ok = await push.PushAsync(nodeId, CancellationToken.None);

            if (!ok)
                logger.LogWarning(
                    "PACS destinations push to node {NodeId} failed — node will sync on next config pull",
                    nodeId);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex,
                "PACS destinations push to node {NodeId} threw — node will sync on next config pull",
                nodeId);
        }
    }
}
