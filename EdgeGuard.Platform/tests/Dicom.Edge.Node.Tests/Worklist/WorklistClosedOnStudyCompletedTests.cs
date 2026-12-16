using Dicom.Edge.Abstractions.Events;
using Dicom.Edge.Abstractions.Metrics;
using Dicom.Edge.Contracts.Hl7;
using Dicom.Edge.Models.Core;
using Dicom.Edge.Models.Enums;
using Dicom.Edge.Models.Patient;
using Dicom.Edge.Node.Persistence.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using DbWorklistItem = Dicom.Edge.Models.Worklist.WorklistItem;

namespace Dicom.Edge.Node.Tests.Worklist;

/// <summary>
/// Una orden de worklist cuyo estudio ya se completó no debe volver a ofrecerse a la
/// modalidad: si se ofrece, el técnico puede adquirir dos veces sobre la misma orden.
/// Todos los datos son sintéticos.
/// </summary>
public sealed class WorklistClosedOnStudyCompletedTests : IDisposable
{
    private static readonly DateTime Today = new(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);

    private readonly NodeDbFixture _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task Completing_a_study_hides_its_order_from_the_modality_worklist()
    {
        await SeedOrderAsync("ACC-SYN-001");
        await SeedOrderAsync("ACC-SYN-002");
        await SeedReceivingStudyAsync("1.2.826.0.1.3680043.99.1", "ACC-SYN-001");

        await NewWatcher().DetectCompletedStudiesAsync(CancellationToken.None);

        var worklist = await NewManager().QueryAsync(Today, Today.AddDays(1), null);
        Assert.Equal(["ACC-SYN-002"], worklist.Select(w => w.AccessionNumber));
        Assert.Equal("completed", await StatusOfAsync("ACC-SYN-001"));

        // El estado del estudio y el de la orden se guardan juntos.
        await using var ctx = _db.CreateDbContext();
        var study = await ctx.Studies.SingleAsync();
        Assert.Equal(StudyStatus.Completed, study.Status);
    }

    [Fact]
    public async Task A_study_still_receiving_images_keeps_its_order_visible()
    {
        await SeedOrderAsync("ACC-SYN-003");
        await SeedReceivingStudyAsync(
            "1.2.826.0.1.3680043.99.3", "ACC-SYN-003", lastImageAt: DateTime.UtcNow);

        await NewWatcher().DetectCompletedStudiesAsync(CancellationToken.None);

        Assert.Equal("pending", await StatusOfAsync("ACC-SYN-003"));
        Assert.Single(await NewManager().GetActiveItemsAsync());
    }

    [Fact]
    public async Task Accession_padded_by_DICOM_still_closes_the_order()
    {
        // El VR SH puede llegar con relleno de espacios desde la modalidad.
        await SeedOrderAsync("ACC-SYN-004");
        await SeedReceivingStudyAsync("1.2.826.0.1.3680043.99.4", "ACC-SYN-004 ");

        await NewWatcher().DetectCompletedStudiesAsync(CancellationToken.None);

        Assert.Equal("completed", await StatusOfAsync("ACC-SYN-004"));
    }

    [Fact]
    public async Task A_study_without_order_completes_without_touching_the_worklist()
    {
        await SeedOrderAsync("ACC-SYN-005");
        await SeedReceivingStudyAsync("1.2.826.0.1.3680043.99.5", accession: null);

        await NewWatcher().DetectCompletedStudiesAsync(CancellationToken.None);

        Assert.Equal("pending", await StatusOfAsync("ACC-SYN-005"));
    }

    [Fact]
    public async Task Resending_a_completed_order_from_the_HIS_does_not_reopen_it()
    {
        await SeedOrderAsync("ACC-SYN-006");
        await SeedReceivingStudyAsync("1.2.826.0.1.3680043.99.6", "ACC-SYN-006");
        await NewWatcher().DetectCompletedStudiesAsync(CancellationToken.None);

        var result = await NewManager().AcceptWorklistItemAsync(new Hl7WorklistPushRequest
        {
            HubMessageId = Guid.NewGuid(),
            MessageType = "ORM",
            TriggerEvent = "O01",
            RawContent = string.Empty,
            AccessionNumber = "ACC-SYN-006",
            ProcedureDescription = "PROCEDIMIENTO SINTETICO ACTUALIZADO",
        });

        Assert.True(result.Accepted);
        Assert.Equal("completed", await StatusOfAsync("ACC-SYN-006"));
        Assert.Empty(await NewManager().GetActiveItemsAsync());
    }

    // ── Construcción ─────────────────────────────────────────────────────

    private StudyCompletionWatcherService NewWatcher() => new(
        _db,
        NodeSettingsStub.WithCompletionTimeout(30),
        InertProxy.Create<IEventBus>(),
        InertProxy.Create<IMetricsCollector>(),
        NullLogger<StudyCompletionWatcherService>.Instance);

    private SqliteWorklistManager NewManager() =>
        new(_db, NullLogger<SqliteWorklistManager>.Instance);

    private async Task SeedOrderAsync(string accession)
    {
        await using var ctx = _db.CreateDbContext();
        ctx.WorklistItems.Add(new DbWorklistItem
        {
            AccessionNumber = accession,
            PatientId = "PID-SYN-1",
            PatientName = "SINTETICO^PACIENTE",
            ScheduledDate = Today,
            Modality = "CT",
            ProcedureDescription = "PROCEDIMIENTO SINTETICO",
        });
        await ctx.SaveChangesAsync();
    }

    private async Task SeedReceivingStudyAsync(
        string studyUid, string? accession, DateTime? lastImageAt = null)
    {
        await using var ctx = _db.CreateDbContext();
        if (!await ctx.Patients.AnyAsync())
            ctx.Patients.Add(new DicomPatient { PatientId = "PID-SYN-1", PatientName = "SINTETICO^PACIENTE", Sex = "O" });

        ctx.Studies.Add(new DicomStudy
        {
            StudyInstanceUid = studyUid,
            PatientId = "PID-SYN-1",
            PatientName = "SINTETICO^PACIENTE",
            AccessionNumber = accession,
            Status = StudyStatus.Receiving,
            SourceAeTitle = "MOD-SYN",
            EdgeNodeId = "NODE-SYN",
            ReceivedAt = DateTime.UtcNow.AddMinutes(-10),
            LastImageReceivedAt = lastImageAt ?? DateTime.UtcNow.AddMinutes(-5),
        });
        await ctx.SaveChangesAsync();
    }

    private async Task<string> StatusOfAsync(string accession)
    {
        await using var ctx = _db.CreateDbContext();
        return await ctx.WorklistItems
            .Where(w => w.AccessionNumber == accession)
            .Select(w => EF.Property<string>(w, "status"))
            .SingleAsync();
    }
}
