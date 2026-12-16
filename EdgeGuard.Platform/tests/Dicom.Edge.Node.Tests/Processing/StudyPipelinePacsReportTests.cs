using Dicom.Edge.Abstractions.Metrics;
using Dicom.Edge.Abstractions.Monitoring;
using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Node.Processing;
using Dicom.Edge.Node.Queue;
using Dicom.Edge.Node.Router;
using Dicom.Edge.Node.Sender;
using Dicom.Edge.Node.Tests.Worklist;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dicom.Edge.Node.Tests.Processing;

/// <summary>
/// El nodo reporta al Hub el resultado de cada PACS destino (ADR-003). Antes solo mandaba
/// el AE del primero y un estado global, y un envío parcial se veía como completo.
/// </summary>
public sealed class StudyPipelinePacsReportTests
{
    private const string StudyUid = "1.2.826.0.1.3680043.77.10";

    private static readonly PacsDestination Central = new() { Id = "pacs-a", AeTitle = "AE_A", Host = "10.0.0.1", Port = 104 };
    private static readonly PacsDestination Backup = new() { Id = "pacs-b", AeTitle = "AE_B", Host = "10.0.0.2", Port = 104 };

    private readonly List<StudyPacsStatusNotifyRequest> _reports = [];

    [Fact]
    public async Task Reporta_cada_destino_al_empezar_y_al_terminar()
    {
        var pipeline = NewPipeline([Central, Backup], failing: "AE_B");

        await pipeline.ProcessStudyAsync(WorkItem());

        Assert.Equal(2, _reports.Count);

        var sending = _reports[0];
        Assert.Equal("Sending", sending.Status);
        Assert.Equal(["pacs-a", "pacs-b"], sending.Destinations!.Select(d => d.PacsId));
        Assert.All(sending.Destinations!, d => Assert.Equal("Sending", d.Status));

        var final = _reports[1];
        Assert.Equal("SentToPacs", final.Status); // global, para un Hub anterior a la 1.6
        Assert.Equal("AE_A", final.TargetPacsAeTitle);

        var a = final.Destinations!.Single(d => d.PacsId == "pacs-a");
        Assert.Equal("SentToPacs", a.Status);
        Assert.NotNull(a.SentAt);

        var b = final.Destinations!.Single(d => d.PacsId == "pacs-b");
        Assert.Equal("Failed", b.Status);
        Assert.Equal("Association rejected", b.Error);
        Assert.Null(b.SentAt);
    }

    [Fact]
    public async Task Sin_destinos_reporta_el_fallo_sin_lista()
    {
        var pipeline = NewPipeline([], failing: null);

        await pipeline.ProcessStudyAsync(WorkItem());

        var report = Assert.Single(_reports);
        Assert.Equal("Failed", report.Status);
        Assert.Null(report.Destinations);
    }

    // ── Construcción ─────────────────────────────────────────────────────

    private static NodeWorkItem WorkItem() => new()
    {
        Id = Guid.NewGuid().ToString(),
        StudyInstanceUid = StudyUid,
        Type = NodeWorkItemType.PacsSend,
    };

    private StudyPipeline NewPipeline(IReadOnlyList<PacsDestination> destinations, string? failing) => new(
        new FixedRouter(destinations),
        new ScriptedSender(failing),
        RecordingNotifier(),
        InertProxy.Create<IMetricsCollector>(),
        NullLogger<StudyPipeline>.Instance);

    private IStudyHubNotifier RecordingNotifier() => new RecordingHubNotifier(_reports);

    /// <summary>Guarda cada aviso de estado de PACS tal como saldría hacia el Hub.</summary>
    private sealed class RecordingHubNotifier(List<StudyPacsStatusNotifyRequest> reports) : IStudyHubNotifier
    {
        public Task<bool> NotifyStudyCompletedAsync(
            string nodeId, string studyInstanceUid, string? patientId, string? patientName,
            string? accessionNumber, int instanceCount, long totalSizeBytes, DateTime? studyDate = null,
            string? studyDescription = null, int seriesCount = 0, DateTime? patientBirthDate = null,
            string? patientSex = null, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> NotifyStudyProgressAsync(
            string nodeId, string studyInstanceUid, string? accessionNumber, string? patientId,
            string? patientName, int instanceCount, long totalSizeBytes, DateTime? studyDate = null,
            string? studyDescription = null, int seriesCount = 0, DateTime? patientBirthDate = null,
            string? patientSex = null, CancellationToken ct = default) => Task.FromResult(true);

        public Task<bool> NotifyPacsSendStatusAsync(
            string nodeId, string studyInstanceUid, string status, string? targetPacsAeTitle = null,
            string? error = null, IReadOnlyList<PacsDestinationStatus>? destinations = null,
            CancellationToken ct = default)
        {
            reports.Add(new StudyPacsStatusNotifyRequest
            {
                NodeId = "node-1",
                StudyInstanceUid = studyInstanceUid,
                Status = status,
                TargetPacsAeTitle = targetPacsAeTitle,
                Error = error,
                Destinations = destinations,
            });
            return Task.FromResult(true);
        }
    }

    private sealed class FixedRouter(IReadOnlyList<PacsDestination> destinations) : IStudyRouter
    {
        public Task<IReadOnlyList<PacsDestination>> ResolveDestinationsAsync(StudyRoutingContext context, CancellationToken ct = default) =>
            Task.FromResult(destinations);

        public Task<IReadOnlyList<PacsDestination>> ResolveExplicitDestinationsAsync(IReadOnlyList<string> pacsIds, CancellationToken ct = default) =>
            Task.FromResult(destinations);
    }

    private sealed class ScriptedSender(string? failingAe) : IPacsSender
    {
        public Task<PacsSendResult> SendStudyAsync(string studyInstanceUid, PacsDestination destination, CancellationToken ct = default) =>
            Task.FromResult(destination.AeTitle == failingAe
                ? PacsSendResult.Fail(studyInstanceUid, destination.AeTitle, "Association rejected")
                : PacsSendResult.Ok(studyInstanceUid, destination.AeTitle, 3, TimeSpan.FromSeconds(1)));

        public Task<PacsCEchoVerifyResult> VerifyConnectionAsync(PacsDestination destination, CancellationToken ct = default) =>
            Task.FromResult(PacsCEchoVerifyResult.Ok(1));
    }
}
