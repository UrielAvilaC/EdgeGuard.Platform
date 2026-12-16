using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Application.Edge;
using Dicom.Edge.Hub.Domain.Aggregates.Studies;
using Dicom.Edge.Hub.Domain.ValueObjects;
using Dicom.Edge.Models.Enums;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Dicom.Edge.Hub.Tests;

/// <summary>
/// Registro del envío por destino PACS (ADR-003). Antes «PACS Destino» nunca se llenaba,
/// y un envío que entraba en un PACS y fallaba en otro se veía como completo.
/// Todos los datos son sintéticos.
/// </summary>
public class StudyPacsDeliveryTests : IClassFixture<HubSqliteFixture>
{
    private readonly HubSqliteFixture _db;

    public StudyPacsDeliveryTests(HubSqliteFixture db) => _db = db;

    private static Study NewStudy() => Study.Create(
        DicomUid.Create($"1.2.826.0.1.3680043.77.{Random.Shared.Next(100000, 999999)}"),
        patientName: "SINTETICO^PACIENTE");

    private static PacsDeliveryReport Sent(string id, string ae) =>
        new(id, ae, StudyPacsStatus.Sent, SentAt: new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc));

    private static PacsDeliveryReport Failed(string id, string ae, string error = "Association rejected") =>
        new(id, ae, StudyPacsStatus.Failed, error);

    // ── Estado agregado ─────────────────────────────────────────────────

    [Fact]
    public void EnvioParcial_QuedaEnviado_ConElDestinoFallidoContado()
    {
        var study = NewStudy();

        study.ApplyPacsDeliveryReports("node-1", [Sent("pacs-a", "AE_A"), Failed("pacs-b", "AE_B")]);

        Assert.Equal(StudyPacsStatus.Sent, study.PacsStatus);
        Assert.Equal(1, study.FailedPacsDeliveryCount);
        Assert.Equal(2, study.PacsDeliveries.Count);
        Assert.Equal("pacs-a", study.TargetPacsId);
        Assert.NotNull(study.SentToPacsAt);
        Assert.Contains("AE_B", study.PacsSendLastError);
    }

    [Fact]
    public void TodosLosDestinosFallidos_QuedaFallido()
    {
        var study = NewStudy();

        study.ApplyPacsDeliveryReports("node-1", [Failed("pacs-a", "AE_A"), Failed("pacs-b", "AE_B")]);

        Assert.Equal(StudyPacsStatus.Failed, study.PacsStatus);
        Assert.Equal(1, study.RetryCount);
        Assert.Equal(2, study.FailedPacsDeliveryCount);
    }

    [Fact]
    public void MientrasUnDestinoSigueEnviandose_NoSeDaPorEnviado()
    {
        var study = NewStudy();

        study.ApplyPacsDeliveryReports("node-1",
        [
            Sent("pacs-a", "AE_A"),
            new PacsDeliveryReport("pacs-b", "AE_B", StudyPacsStatus.Sending),
        ]);

        Assert.Equal(StudyPacsStatus.Sending, study.PacsStatus);
        Assert.Null(study.SentToPacsAt);
    }

    [Fact]
    public void ElMismoDestinoReportadoDosVeces_ActualizaLaMismaEntrega()
    {
        var study = NewStudy();

        study.ApplyPacsDeliveryReports("node-1", [new PacsDeliveryReport("pacs-a", "AE_A", StudyPacsStatus.Sending)]);
        study.ApplyPacsDeliveryReports("node-1", [Sent("pacs-a", "AE_A")]);

        var delivery = Assert.Single(study.PacsDeliveries);
        Assert.Equal(StudyPacsStatus.Sent, delivery.Status);
        Assert.Equal(1, delivery.Attempts);
        Assert.Equal(1, study.PacsSendAttempts);
    }

    [Fact]
    public void UnaEntregaSoloConAe_SeCompletaCuandoLlegaElId()
    {
        var study = NewStudy();

        study.ApplyPacsDeliveryReports("node-1", [new PacsDeliveryReport(null, "AE_A", StudyPacsStatus.Sending)]);
        study.ApplyPacsDeliveryReports("node-1", [Sent("pacs-a", "ae_a")]);

        var delivery = Assert.Single(study.PacsDeliveries);
        Assert.Equal("pacs-a", delivery.PacsId);
    }

    [Fact]
    public void ReenviarAUnPacs_SoloReabreEseDestino_YNoUneIdsConComa()
    {
        var study = NewStudy();
        study.ApplyPacsDeliveryReports("node-1", [Sent("pacs-a", "AE_A"), Failed("pacs-b", "AE_B")]);

        study.MarkRequeuedManually(["pacs-b"]);

        Assert.Equal(StudyPacsStatus.Queued, study.PacsStatus);
        Assert.Equal("pacs-b", study.TargetPacsId);
        Assert.Equal(StudyPacsStatus.Sent, study.PacsDeliveries.Single(d => d.PacsId == "pacs-a").Status);
        Assert.Equal(StudyPacsStatus.Queued, study.PacsDeliveries.Single(d => d.PacsId == "pacs-b").Status);
    }

    // ── Aviso del nodo ──────────────────────────────────────────────────

    private static Task<string?> ResolveNone(string ae, CancellationToken ct) => Task.FromResult<string?>(null);

    [Fact]
    public async Task AvisoConDestinos_SeTraduceUnoAUno()
    {
        var request = new StudyPacsStatusNotifyRequest
        {
            NodeId = "node-1",
            StudyInstanceUid = "1.2.826.0.1.3680043.77.1",
            Status = "SentToPacs",
            Destinations =
            [
                new PacsDestinationStatus { PacsId = "pacs-a", AeTitle = "AE_A", Status = "SentToPacs" },
                new PacsDestinationStatus { PacsId = "pacs-b", AeTitle = "AE_B", Status = "Failed", Error = "Timeout" },
            ],
        };

        var reports = await PacsDeliveryReportMapper.MapAsync(request, ResolveNone, CancellationToken.None);

        Assert.NotNull(reports);
        Assert.Collection(reports,
            r => Assert.Equal((StudyPacsStatus.Sent, "pacs-a"), (r.Status, r.PacsId)),
            r => Assert.Equal((StudyPacsStatus.Failed, "Timeout"), (r.Status, r.Error)));
    }

    [Fact]
    public async Task AvisoDeNodoAnterior_ResuelveElAeAUnPacsDelHub()
    {
        var request = new StudyPacsStatusNotifyRequest
        {
            NodeId = "node-1",
            StudyInstanceUid = "1.2.826.0.1.3680043.77.2",
            Status = "SentToPacs",
            TargetPacsAeTitle = "AE_A ",
        };

        var reports = await PacsDeliveryReportMapper.MapAsync(
            request, (ae, _) => Task.FromResult<string?>(ae == "AE_A" ? "pacs-a" : null), CancellationToken.None);

        var report = Assert.Single(reports!);
        Assert.Equal(("pacs-a", "AE_A", StudyPacsStatus.Sent), (report.PacsId, report.PacsAeTitle, report.Status));
    }

    [Fact]
    public async Task AvisoDeNodoAnterior_ConAeDesconocido_QuedaIdentificadoPorAe()
    {
        var request = new StudyPacsStatusNotifyRequest
        {
            NodeId = "node-1",
            StudyInstanceUid = "1.2.826.0.1.3680043.77.3",
            Status = "Failed",
            TargetPacsAeTitle = "OTRO_AE",
            Error = "Refused",
        };

        var report = Assert.Single((await PacsDeliveryReportMapper.MapAsync(request, ResolveNone, CancellationToken.None))!);

        Assert.Null(report.PacsId);
        Assert.Equal("OTRO_AE", report.PacsAeTitle);
        Assert.Equal("Refused", report.Error);
    }

    [Fact]
    public async Task AvisoSinDestinoIdentificable_DevuelveListaVacia()
    {
        var request = new StudyPacsStatusNotifyRequest
        {
            NodeId = "node-1",
            StudyInstanceUid = "1.2.826.0.1.3680043.77.4",
            Status = "Failed",
        };

        Assert.Empty((await PacsDeliveryReportMapper.MapAsync(request, ResolveNone, CancellationToken.None))!);
    }

    [Fact]
    public async Task EstadoDesconocido_SeRechaza()
    {
        var request = new StudyPacsStatusNotifyRequest
        {
            NodeId = "node-1",
            StudyInstanceUid = "1.2.826.0.1.3680043.77.5",
            Status = "Bogus",
            TargetPacsAeTitle = "AE_A",
        };

        Assert.Null(await PacsDeliveryReportMapper.MapAsync(request, ResolveNone, CancellationToken.None));
    }

    // ── Persistencia ────────────────────────────────────────────────────

    [Fact]
    public async Task LasEntregasSeGuardanYSeRecuperanConElEstudio()
    {
        var study = NewStudy();
        study.ApplyPacsDeliveryReports("node-1", [Sent("pacs-a", "AE_A"), Failed("pacs-b", "AE_B")]);

        await using (var ctx = _db.NewContext())
        {
            ctx.Studies.Add(study);
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.NewContext())
        {
            var loaded = await ctx.Studies.Include(s => s.PacsDeliveries).SingleAsync(s => s.Id == study.Id);

            Assert.Equal(2, loaded.PacsDeliveries.Count);
            Assert.Equal(1, loaded.FailedPacsDeliveryCount);
            Assert.Equal("AE_B", loaded.PacsDeliveries.Single(d => d.Status == StudyPacsStatus.Failed).PacsAeTitle);
        }
    }

    [Fact]
    public async Task UnaEntregaNuevaSobreUnEstudioCargado_SeInsertaNoSeActualiza()
    {
        // El agregado crea la entrega con su id ya asignado; EF debe tratarla como nueva al
        // descubrirla en un estudio rastreado, no intentar un UPDATE de una fila inexistente.
        var study = NewStudy();
        await using (var ctx = _db.NewContext())
        {
            ctx.Studies.Add(study);
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.NewContext())
        {
            var tracked = await ctx.Studies.Include(s => s.PacsDeliveries).SingleAsync(s => s.Id == study.Id);
            tracked.ApplyPacsDeliveryReports("node-1", [Sent("pacs-a", "AE_A")]);
            await ctx.SaveChangesAsync();
        }

        await using (var ctx = _db.NewContext())
        {
            Assert.Equal(1, await ctx.StudyPacsDeliveries.CountAsync(d => d.StudyId == study.Id));
        }
    }
}
