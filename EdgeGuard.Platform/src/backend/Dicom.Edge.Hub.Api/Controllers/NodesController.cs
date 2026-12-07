using Dicom.Edge.Common.Filters;
using Dicom.Edge.Common.Pagination;
using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Api.Extensions;
using Dicom.Edge.Hub.Api.Mapping;
using Dicom.Edge.Hub.Application.Edge;
using Dicom.Edge.Hub.Application.Nodes;
using Dicom.Edge.Hub.Domain.Aggregates.HealthChecks;
using Dicom.Edge.Hub.Domain.Aggregates.Nodes;
using Dicom.Edge.Security.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
namespace Dicom.Edge.Hub.Api.Controllers;

[ApiController]
[Route("api/nodes")]
[Authorize(Policy = Policies.ViewNodes)]
[EnableRateLimiting("api")]
public class NodesController : ControllerBase
{
    private readonly INodeRepository _nodeRepository;
    private readonly INodeService _nodeService;
    private readonly IBootstrapTokenService _bootstrapTokenService;
    private readonly INodeTelemetryRepository _telemetryRepository;
    private readonly ILogger<NodesController> _logger;

    public NodesController(
        INodeRepository nodeRepository,
        INodeService nodeService,
        IBootstrapTokenService bootstrapTokenService,
        INodeTelemetryRepository telemetryRepository,
        ILogger<NodesController> logger)
    {
        _nodeRepository        = nodeRepository;
        _nodeService           = nodeService;
        _bootstrapTokenService = bootstrapTokenService;
        _telemetryRepository   = telemetryRepository;
        _logger                = logger;
    }

    [HttpGet]
    public async Task<IActionResult> GetPaged([FromQuery] NodeFilter filter, CancellationToken ct = default)
    {
        var pagination = new PaginationRequest { Page = filter.Page, PageSize = filter.PageSize };
        var criteria = new NodeFilterCriteria
        {
            Search = filter.Search,
            Status = filter.Status,
            IsEnabled = filter.IsEnabled,
            SortBy = filter.SortBy,
            SortDir = filter.SortDir
        };
        var result = await _nodeRepository.GetFilteredPagedAsync(pagination, criteria, ct);
        return Ok(result.ToPagedResponse(n => n.ToDto()));
    }

    [HttpGet("all")]
    public async Task<IActionResult> GetAll(CancellationToken ct)
    {
        var nodes = await _nodeRepository.GetAllAsync(ct);
        return Ok(nodes.Select(n => n.ToDto()));
    }

    [HttpGet("active")]
    public async Task<IActionResult> GetActive(CancellationToken ct)
    {
        var nodes = await _nodeRepository.GetActiveNodesAsync(ct);
        return Ok(nodes.Select(n => n.ToDto()));
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(string id, CancellationToken ct)
    {
        var node = await _nodeRepository.GetWithPacsAssignmentsAsync(id, ct);
        return node is null ? NotFound() : Ok(node.ToDto());
    }

    [HttpPost]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public async Task<IActionResult> Create([FromBody] CreateNodeRequest request, CancellationToken ct)
    {
        var node = await _nodeService.CreateAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = node.Id }, node.ToDto());
    }

    [HttpPut("{id}")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateNodeRequest request, CancellationToken ct)
    {
        var found = await _nodeService.UpdateAsync(id, request, ct);
        return found ? NoContent() : NotFound();
    }

    [HttpPut("{id}/enable")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public async Task<IActionResult> Enable(string id, CancellationToken ct)
    {
        var found = await _nodeService.EnableAsync(id, ct);
        return found ? NoContent() : NotFound();
    }

    [HttpPut("{id}/disable")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public async Task<IActionResult> Disable(string id, CancellationToken ct)
    {
        var found = await _nodeService.DisableAsync(id, ct);
        return found ? NoContent() : NotFound();
    }

    /// <summary>
    /// DELETE /api/nodes/{id} — Retira el nodo del catálogo.
    ///
    /// <para>Borrado lógico: la fila y todo su historial —estudios recibidos, telemetría,
    /// chequeos de salud, auditoría— se conservan, porque nada de eso es clave foránea y
    /// un borrado real dejaría registros clínicos apuntando a un nodo inexistente.</para>
    /// </summary>
    [HttpDelete("{id}")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        var found = await _nodeService.DeleteAsync(id, ct);
        return found ? NoContent() : NotFound();
    }

    // ── PACS Assignments ──────────────────────────────────────────────────────

    /// <summary>PUT /api/nodes/{id}/pacs — Deja asignados exactamente los PACS pedidos.</summary>
    /// <remarks>
    /// Es lo que usa el diálogo de asignación: todos los cambios en una transacción. Las
    /// asignaciones heredadas del Hub no se tocan.
    /// </remarks>
    [HttpPut("{id}/pacs")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public Task<IActionResult> SyncPacs(string id, [FromBody] SyncNodePacsRequest request, CancellationToken ct) =>
        HandleAssignmentAsync(() => _nodeService.SyncPacsAsync(id, request, this.CurrentAuditActor(), ct));

    /// <summary>PUT /api/nodes/{id}/pacs/{pacsId} — Assigns a PACS server to a node.</summary>
    [HttpPut("{id}/pacs/{pacsId}")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public Task<IActionResult> AssignPacs(
        string id, string pacsId, [FromBody] AssignPacsRequest request, CancellationToken ct) =>
        HandleAssignmentAsync(() => _nodeService.AssignPacsAsync(id, pacsId, request, this.CurrentAuditActor(), ct));

    /// <summary>DELETE /api/nodes/{id}/pacs/{pacsId} — Removes a PACS assignment from a node.</summary>
    [HttpDelete("{id}/pacs/{pacsId}")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public Task<IActionResult> UnassignPacs(string id, string pacsId, CancellationToken ct) =>
        HandleAssignmentAsync(() => _nodeService.UnassignPacsAsync(id, pacsId, this.CurrentAuditActor(), ct));

    /// <summary>
    /// Traduce el resultado de una operación de asignación a HTTP.
    /// </summary>
    /// <remarks>
    /// <c>Node.UpdatedAt</c> es token de concurrencia, así que dos escrituras cruzadas sobre
    /// el mismo nodo hacen que la segunda lance <see cref="DbUpdateConcurrencyException"/>.
    /// Sin esta traducción salía como 500 genérico. Es un 409 porque el usuario decidió
    /// sobre un estado que ya cambió: lo correcto es recargar y volver a decidir, no
    /// reintentar a ciegas y pisar el cambio del otro. Se captura aquí porque la capa de
    /// aplicación no conoce EF.
    /// </remarks>
    private async Task<IActionResult> HandleAssignmentAsync(Func<Task<PacsAssignmentOutcome>> operation)
    {
        try
        {
            return await operation() switch
            {
                PacsAssignmentOutcome.Ok => NoContent(),
                PacsAssignmentOutcome.InvalidPacs => NotFound(new { message = "El servidor PACS no existe o no está asignado." }),
                _ => NotFound(),
            };
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { message = "El nodo cambió mientras se editaba. Recargue y vuelva a intentarlo." });
        }
    }

    [HttpGet("count")]
    public async Task<IActionResult> Count(CancellationToken ct)
    {
        var count = await _nodeRepository.CountAsync(ct);
        return Ok(new CountDto { Count = count });
    }

    // ── Telemetry ────────────────────────────────────────────────────────────

    /// <summary>GET /api/nodes/{id}/telemetry — Returns the last N telemetry records for a node.</summary>
    [HttpGet("{id}/telemetry")]
    public async Task<IActionResult> GetTelemetry(
        string id,
        [FromQuery] int limit = 50,
        CancellationToken ct = default)
    {
        var records = await _telemetryRepository.GetByNodeAsync(id, limit, ct);
        return Ok(records.Select(r => r.ToDto()));
    }

    // ── PACS C-ECHO Status ────────────────────────────────────────────────────

    /// <summary>
    /// GET /api/nodes/{id}/pacs-echo — Últimos resultados C-ECHO <b>de este nodo</b> contra
    /// los PACS que tiene asignados.
    ///
    /// <para>Se sirve del store en vivo y, si está vacío porque el Hub se reinició, de lo
    /// persistido en las asignaciones del nodo.</para>
    /// </summary>
    [HttpGet("{id}/pacs-echo")]
    public async Task<IActionResult> GetPacsEchoStatus(
        string id,
        [FromServices] INodePacsEchoQuery pacsEchoQuery,
        CancellationToken ct = default)
    {
        var status = await pacsEchoQuery.GetAsync(id, ct);
        if (status is null)
            return NotFound(new { message = $"No PACS echo report received yet from node '{id}'." });

        return Ok(status);
    }

    // ── Bootstrap Tokens ─────────────────────────────────────────────

    /// <summary>
    /// POST /api/nodes/bootstrap-tokens — Generates a one-time bootstrap token.
    /// The raw token is returned once. The admin copies it to the node's appsettings.
    /// </summary>
    [HttpPost("bootstrap-tokens")]
    [Authorize(Policy = Policies.ManageEdgeNodes)]
    public async Task<IActionResult> CreateBootstrapToken(
        [FromBody] CreateBootstrapTokenRequest request, CancellationToken ct)
    {
        var userId = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var result = await _bootstrapTokenService.GenerateAsync(request, userId, ct);
        return Ok(result);
    }
}
