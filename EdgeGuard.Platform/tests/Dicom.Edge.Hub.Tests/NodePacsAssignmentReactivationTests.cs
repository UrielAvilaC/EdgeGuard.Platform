using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Api.Controllers;
using Dicom.Edge.Hub.Api.Mapping;
using Dicom.Edge.Hub.Application.Edge;
using Dicom.Edge.Hub.Application.NodeConfiguration;
using Dicom.Edge.Hub.Application.Nodes;
using Dicom.Edge.Hub.Domain.Aggregates.Audit;
using Dicom.Edge.Hub.Domain.Aggregates.Nodes;
using Dicom.Edge.Hub.Domain.Aggregates.Pacs;
using Dicom.Edge.Hub.Domain.ValueObjects;
using Dicom.Edge.Hub.Persistence.Context;
using Dicom.Edge.Hub.Persistence.Repositories;
using Dicom.Edge.Hub.Persistence.UnitOfWork;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Dicom.Edge.Hub.Tests;

/// <summary>
/// Fija el ciclo de vida de la asignación nodo–PACS: una sola fila por par, que se
/// reactiva en lugar de duplicarse, y un guardado del diálogo que es atómico.
///
/// <para>El defecto que motiva este archivo: desvincular desactivaba la fila y reasignar
/// creaba otra, así que cada ciclo sumaba una. La pantalla pintaba todas con el nombre y
/// el C-ECHO del PACS vivo, y el escritor del C-ECHO lanzaba al indexar por
/// <c>PacsId</c> con claves repetidas, de modo que el estado dejaba de persistirse. Aparte,
/// el diálogo «Gestionar» mandaba en paralelo un PUT y un DELETE por PACS sobre el mismo
/// nodo; el token de concurrencia de <c>Node.UpdatedAt</c> tumbaba todas menos una y el
/// cambio quedaba a medias.</para>
///
/// <para>Como en el resto del proyecto, se verifica releyendo desde un contexto nuevo: el
/// rastreador de cambios del contexto que operó daría verde con el defecto intacto.</para>
/// </summary>
public class NodePacsAssignmentReactivationTests : IClassFixture<HubSqliteFixture>
{
    private readonly HubSqliteFixture _db;

    public NodePacsAssignmentReactivationTests(HubSqliteFixture db) => _db = db;

    // ── Dominio ──────────────────────────────────────────────────────────────

    [Fact]
    public void Reasignar_TrasDesvincular_ReactivaLaMismaFila_ConElCEchoLimpio()
    {
        var nodo = NuevoNodo();
        nodo.AssignPacs("pacs-a");
        var original = nodo.PacsAssignments.Single();
        original.UpdateCEchoResult(false, DateTime.UtcNow, error: "Connection refused");

        nodo.UnassignPacs("pacs-a");
        var cambio = nodo.AssignPacs("pacs-a", cEchoIntervalSeconds: 120);

        Assert.Equal(PacsAssignmentChange.Reactivated, cambio);
        var fila = Assert.Single(nodo.PacsAssignments);
        Assert.Same(original, fila);
        Assert.True(fila.IsActive);
        Assert.Equal(120, fila.CEchoIntervalSeconds);
        // El veredicto anterior a la desvinculación ya no describe nada.
        Assert.Null(fila.LastCEchoAt);
        Assert.Null(fila.LastCEchoSuccess);
        Assert.Null(fila.LastCEchoError);
    }

    [Fact]
    public void Asignar_UnPacsYaActivo_NoCambiaNada()
    {
        var nodo = NuevoNodo();
        nodo.AssignPacs("pacs-a");
        nodo.ClearDomainEvents();

        var cambio = nodo.AssignPacs("pacs-a");

        Assert.Equal(PacsAssignmentChange.None, cambio);
        Assert.Single(nodo.PacsAssignments);
        Assert.Empty(nodo.DomainEvents);
    }

    [Fact]
    public void CincoCiclos_DejanUnaSolaFila()
    {
        var nodo = NuevoNodo();
        for (var i = 0; i < 5; i++)
        {
            nodo.AssignPacs("pacs-a");
            nodo.UnassignPacs("pacs-a");
        }
        nodo.AssignPacs("pacs-a");

        var fila = Assert.Single(nodo.PacsAssignments);
        Assert.True(fila.IsActive);
    }

    [Fact]
    public void Desvincular_UnPacsNoAsignado_InformaQueNoHuboCambio()
    {
        var nodo = NuevoNodo();

        Assert.False(nodo.UnassignPacs("pacs-a"));
    }

    [Fact]
    public void Sincronizar_AplicaAltasYBajasEnUnaSolaOperacion()
    {
        var nodo = NuevoNodo();
        nodo.AssignPacs("pacs-a");
        nodo.AssignPacs("pacs-b");

        var cambios = nodo.SyncPacs([new PacsAssignmentTarget("pacs-b", 300), new PacsAssignmentTarget("pacs-c", 60)]);

        Assert.Equal(
            new[] { ("pacs-a", PacsAssignmentChange.Deactivated), ("pacs-c", PacsAssignmentChange.Created) },
            cambios.Select(c => (c.PacsId, c.Change)).OrderBy(c => c.PacsId).ToArray());
        Assert.Equal(
            new[] { "pacs-b", "pacs-c" },
            nodo.GetActivePacsAssignments().Select(a => a.PacsId).OrderBy(p => p).ToArray());
    }

    [Fact]
    public void Sincronizar_NoTocaLasAsignacionesHeredadasDelHub()
    {
        var nodo = NuevoNodo();
        nodo.AssignPacs("pacs-global", inheritedFromHub: true);

        var cambios = nodo.SyncPacs([]);

        Assert.Empty(cambios);
        Assert.True(nodo.PacsAssignments.Single().IsActive);
    }

    [Fact]
    public void GetActivePacsAssignments_ExcluyeLasInactivas()
    {
        var nodo = NuevoNodo();
        nodo.AssignPacs("pacs-a");
        nodo.AssignPacs("pacs-b");
        nodo.UnassignPacs("pacs-a");

        Assert.Equal("pacs-b", Assert.Single(nodo.GetActivePacsAssignments()).PacsId);
    }

    // ── Esquema: una fila por par (ADR-002) ──────────────────────────────────
    //
    // Antes, aquí había dos pruebas que sembraban duplicados heredados de la 1.4.2 y
    // comprobaban que el código los toleraba. Con el índice único ese estado ya no puede
    // existir: la migración UniqueNodePacsAssignmentPair los consolida antes de que la
    // aplicación arranque, y el esquema rechaza cualquier duplicado nuevo. La consolidación
    // usa SQL de PostgreSQL que no corre sobre SQLite; su verificación está en el PR.

    [Fact]
    public async Task ElEsquema_RechazaUnaSegundaFilaDelMismoPar()
    {
        var pacs = await SembrarPacs();
        var nodeId = await SembrarNodo();
        await using (var contexto = _db.NewContext())
        {
            contexto.NodePacsAssignments.Add(NodePacsAssignment.Create(nodeId, pacs.Id));
            await contexto.SaveChangesAsync();
        }

        await using (var contexto = _db.NewContext())
        {
            contexto.NodePacsAssignments.Add(NodePacsAssignment.Create(nodeId, pacs.Id));
            await Assert.ThrowsAsync<DbUpdateException>(() => contexto.SaveChangesAsync());
        }

        await using var verificacion = _db.NewContext();
        Assert.Equal(1, await verificacion.NodePacsAssignments.CountAsync(a => a.NodeId == nodeId));
    }

    [Fact]
    public async Task ElEsquema_RechazaElDuplicado_AunqueLaPrimeraFilaEsteInactiva()
    {
        // Es el camino exacto que duplicaba en la 1.4.2: desvincular dejaba la fila inactiva
        // y reasignar insertaba otra. El índice viejo incluía IsActive y lo permitía.
        var pacs = await SembrarPacs();
        var nodeId = await SembrarNodo();
        await using (var contexto = _db.NewContext())
        {
            var desvinculada = NodePacsAssignment.Create(nodeId, pacs.Id);
            desvinculada.Deactivate();
            contexto.NodePacsAssignments.Add(desvinculada);
            await contexto.SaveChangesAsync();
        }

        await using var contextoNuevo = _db.NewContext();
        contextoNuevo.NodePacsAssignments.Add(NodePacsAssignment.Create(nodeId, pacs.Id));
        await Assert.ThrowsAsync<DbUpdateException>(() => contextoNuevo.SaveChangesAsync());
    }

    [Fact]
    public async Task TrasReiniciar_ElEstadoReconstruido_IgnoraLasAsignacionesInactivas()
    {
        var activo = await SembrarPacs();
        var retirado = await SembrarPacs();
        string nodeId;
        await using (var contexto = _db.NewContext())
        {
            var nodo = NuevoNodo();
            nodo.AssignPacs(activo.Id);
            nodo.AssignPacs(retirado.Id);
            foreach (var a in nodo.PacsAssignments) a.UpdateCEchoResult(true, DateTime.UtcNow, latencyMs: 5);
            nodo.UnassignPacs(retirado.Id);
            contexto.Nodes.Add(nodo);
            await contexto.SaveChangesAsync();
            nodeId = nodo.Id;
        }

        await using var consulta = _db.NewContext();
        var estado = await new NodePacsEchoQuery(
            new StoreVacio(), new NodeRepository(consulta), new PacsServerRepository(consulta)).GetAsync(nodeId);

        Assert.Equal(activo.AeTitle.Value, Assert.Single(estado!.Destinations).AeTitle);
    }

    // ── Aplicación: sincronización, auditoría y push ─────────────────────────

    [Fact]
    public async Task SincronizarDesdeElDialogo_AplicaCambiosMixtos_ConUnSoloGuardadoYUnSoloPush()
    {
        var a = await SembrarPacs();
        var b = await SembrarPacs();
        var nodeId = await SembrarNodoConPacs(a.Id);
        var outbox = new OutboxEspia();

        await using (var contexto = _db.NewContext())
        {
            var outcome = await CrearServicio(contexto, outbox).SyncPacsAsync(
                nodeId, Sync((b.Id, 60)), Actor());
            Assert.Equal(PacsAssignmentOutcome.Ok, outcome);
        }

        await using var verificacion = _db.NewContext();
        var activas = await verificacion.NodePacsAssignments.AsNoTracking()
            .Where(x => x.NodeId == nodeId && x.IsActive).Select(x => x.PacsId).ToListAsync();
        Assert.Equal(new[] { b.Id }, activas);
        Assert.Equal(new[] { NodePushKind.Config, NodePushKind.Pacs }, outbox.Encolados.Select(e => e.Kind).ToArray());
    }

    [Fact]
    public async Task Sincronizar_ConUnPacsInexistente_NoAplicaNada()
    {
        var a = await SembrarPacs();
        var nodeId = await SembrarNodoConPacs(a.Id);

        await using (var contexto = _db.NewContext())
        {
            var outcome = await CrearServicio(contexto).SyncPacsAsync(
                nodeId, Sync(("no-existe", 60)), Actor());
            Assert.Equal(PacsAssignmentOutcome.InvalidPacs, outcome);
        }

        await using var verificacion = _db.NewContext();
        Assert.True(await verificacion.NodePacsAssignments.AsNoTracking()
            .AnyAsync(x => x.NodeId == nodeId && x.PacsId == a.Id && x.IsActive));
    }

    [Fact]
    public async Task AsignarDesvincularYReasignar_DejaTresRegistrosDeAuditoria_ConElSnapshotDelPacs()
    {
        var pacs = await SembrarPacs();
        var nodeId = await SembrarNodo();

        foreach (var paso in new Func<NodeService, Task<PacsAssignmentOutcome>>[]
                 {
                     s => s.AssignPacsAsync(nodeId, pacs.Id, new AssignPacsRequest(), Actor()),
                     s => s.UnassignPacsAsync(nodeId, pacs.Id, Actor()),
                     s => s.AssignPacsAsync(nodeId, pacs.Id, new AssignPacsRequest(), Actor()),
                 })
        {
            await using var contexto = _db.NewContext();
            Assert.Equal(PacsAssignmentOutcome.Ok, await paso(CrearServicio(contexto)));
        }

        await using var verificacion = _db.NewContext();
        var registros = await verificacion.HubAuditLogs.AsNoTracking()
            .Where(l => l.EventType == AuditEventType.NodePacsAssignmentChanged && l.Details!.Contains(nodeId))
            .OrderBy(l => l.CreatedAt).ToListAsync();

        Assert.Equal(new[] { "PACS asignado", "PACS desvinculado", "PACS reasignado" },
            registros.Select(r => r.Action).ToArray());
        Assert.All(registros, r =>
        {
            Assert.Equal("NodePacsAssignment", r.EntityType);
            Assert.Equal("usuario-qa", r.UserName);
            Assert.Equal("corr-qa", r.CorrelationId);
            Assert.Contains(pacs.AeTitle.Value, r.Details);
            Assert.Contains(pacs.HostName, r.Details);
        });
    }

    [Fact]
    public async Task AsignarUnPacsYaActivo_NoEscribeAuditoriaNiEncolaPush()
    {
        var pacs = await SembrarPacs();
        var nodeId = await SembrarNodoConPacs(pacs.Id);
        var outbox = new OutboxEspia();

        await using (var contexto = _db.NewContext())
        {
            await CrearServicio(contexto, outbox).AssignPacsAsync(nodeId, pacs.Id, new AssignPacsRequest(), Actor());
        }

        await using var verificacion = _db.NewContext();
        Assert.False(await verificacion.HubAuditLogs.AsNoTracking()
            .AnyAsync(l => l.EventType == AuditEventType.NodePacsAssignmentChanged && l.Details!.Contains(nodeId)));
        Assert.Empty(outbox.Encolados);
    }

    // ── API: concurrencia como 409 y DTO solo con activas ────────────────────

    [Fact]
    public async Task GuardadoConcurrente_SobreElMismoNodo_Responde409_NoUnaExcepcion()
    {
        var a = await SembrarPacs();
        var b = await SembrarPacs();
        var nodeId = await SembrarNodo();

        // Dos peticiones leen el nodo antes de que ninguna guarde: lo que hacía el
        // forkJoin del diálogo. La segunda en guardar encuentra el token cambiado.
        await using var primero = _db.NewContext();
        await using var segundo = _db.NewContext();
        var controladorSegundo = CrearControlador(segundo);
        var nodoSegundo = await new NodeRepository(segundo).GetWithPacsAssignmentsAsync(nodeId);
        Assert.NotNull(nodoSegundo);

        var r1 = await CrearControlador(primero).AssignPacs(nodeId, a.Id, new AssignPacsRequest(), default);
        var r2 = await controladorSegundo.AssignPacs(nodeId, b.Id, new AssignPacsRequest(), default);

        Assert.IsType<NoContentResult>(r1);
        var conflicto = Assert.IsType<ConflictObjectResult>(r2);
        Assert.Equal(StatusCodes.Status409Conflict, conflicto.StatusCode);
    }

    [Fact]
    public void ElDtoDelNodo_SoloTraeLasActivas_ConSuIdYSuCEcho()
    {
        var nodo = NuevoNodo();
        nodo.AssignPacs("pacs-a");
        nodo.AssignPacs("pacs-b", cEchoIntervalSeconds: 45);
        nodo.UnassignPacs("pacs-a");
        var activa = nodo.GetActivePacsAssignments().Single();
        activa.UpdateCEchoResult(false, DateTime.UtcNow, error: "timeout", errorReason: "Timeout");

        var dto = Assert.Single(nodo.ToDto().PacsAssignments);

        Assert.Equal(activa.Id, dto.Id);
        Assert.Equal("pacs-b", dto.PacsId);
        Assert.Equal(45, dto.CEchoIntervalSeconds);
        Assert.False(dto.LastCEchoSuccess);
        Assert.Equal("timeout", dto.LastCEchoError);
        Assert.Equal("Timeout", dto.LastCEchoErrorReason);
    }

    // ── Cableado ─────────────────────────────────────────────────────────────

    private static AuditActor Actor() => new("u-1", "usuario-qa", "corr-qa");

    private static SyncNodePacsRequest Sync(params (string PacsId, int Intervalo)[] items) => new()
    {
        Assignments = items.Select(i => new SyncNodePacsItem { PacsId = i.PacsId, CEchoIntervalSeconds = i.Intervalo }).ToList(),
    };

    private static NodeService CrearServicio(HubDbContext contexto, OutboxEspia? outbox = null) => new(
        new NodeRepository(contexto),
        new PacsServerRepository(contexto),
        configService: null!,             // el camino de asignaciones no lo usa
        outbox ?? new OutboxEspia(),
        Options.Create(new NodePushOptions { Async = true }),
        scopeFactory: null!,              // con Async=true no se usa
        new HubUnitOfWork(contexto, NullLogger<HubUnitOfWork>.Instance),
        new HubAuditLogRepository(contexto),
        NullLogger<NodeService>.Instance);

    private static NodesController CrearControlador(HubDbContext contexto)
    {
        var controlador = new NodesController(
            new NodeRepository(contexto),
            CrearServicio(contexto),
            bootstrapTokenService: null!,
            telemetryRepository: null!,
            NullLogger<NodesController>.Instance);
        controlador.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controlador;
    }

    private static NodePacsEchoWriter CrearWriter(HubDbContext contexto) => new(
        new NodeRepository(contexto),
        new PacsServerRepository(contexto),
        new HubUnitOfWork(contexto, NullLogger<HubUnitOfWork>.Instance),
        NullLogger<NodePacsEchoWriter>.Instance);

    private static NodePacsEchoReportRequest Reporte(string nodeId, string ae, bool exito) => new()
    {
        NodeId = nodeId,
        ReportedAtUtc = DateTime.UtcNow,
        Results =
        [
            new PacsEchoDestinationResult
            {
                AeTitle = ae, Host = "127.0.0.1", Port = 104, Success = exito, LatencyMs = 3,
                CheckedAtUtc = DateTime.UtcNow,
            },
        ],
    };

    private static Node NuevoNodo(string? apiEndpoint = "http://10.0.0.1:5000") => Node.Create(
        name: $"NODO-{Guid.NewGuid():N}"[..20],
        aeTitle: AeTitle.Create($"ND{Random.Shared.Next(100000, 999999)}"),
        ipAddress: "127.0.0.1",
        port: 104,
        apiEndpoint: apiEndpoint);

    private async Task<PacsServer> SembrarPacs()
    {
        await using var contexto = _db.NewContext();
        var pacs = PacsServer.Create(
            name: $"PACS-{Random.Shared.Next(1000, 9999)}",
            aeTitle: AeTitle.Create($"AE{Random.Shared.Next(100000, 999999)}"),
            hostName: "10.10.0.1",
            port: 104);
        contexto.PacsServers.Add(pacs);
        await contexto.SaveChangesAsync();
        return pacs;
    }

    private async Task<string> SembrarNodo()
    {
        await using var contexto = _db.NewContext();
        var nodo = NuevoNodo();
        contexto.Nodes.Add(nodo);
        await contexto.SaveChangesAsync();
        return nodo.Id;
    }

    private async Task<string> SembrarNodoConPacs(string pacsId)
    {
        await using var contexto = _db.NewContext();
        var nodo = NuevoNodo();
        nodo.AssignPacs(pacsId);
        contexto.Nodes.Add(nodo);
        await contexto.SaveChangesAsync();
        return nodo.Id;
    }

    /// <summary>
    /// Reproduce lo que dejaron las versiones anteriores: varias filas inactivas del mismo
    /// par, y opcionalmente una activa. El dominio actual ya no puede producirlas, así que
    /// se insertan directamente en la tabla.
    /// </summary>
    private sealed class OutboxEspia : INodeOutbox
    {
        public List<(string NodeId, NodePushKind Kind)> Encolados { get; } = [];

        public Task EnqueueAsync(string nodeId, NodePushKind kind, CancellationToken ct = default)
        {
            Encolados.Add((nodeId, kind));
            return Task.CompletedTask;
        }
    }

    private sealed class StoreVacio : INodePacsEchoStore
    {
        public void Upsert(NodePacsCEchoStatusDto status) { }
        public NodePacsCEchoStatusDto? Get(string nodeId) => null;
    }
}
