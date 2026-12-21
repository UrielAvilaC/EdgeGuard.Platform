using Dicom.Edge.Hub.Domain.Common;
using Dicom.Edge.Models.Enums;

namespace Dicom.Edge.Hub.Domain.Aggregates.Studies;

/// <summary>
/// Estado del envío de un estudio a UN PACS destino (ADR-003). El nodo enruta a N destinos;
/// esta entidad guarda lo que pasó en cada uno, y <see cref="Study.PacsStatus"/> se deriva
/// del conjunto.
/// </summary>
/// <remarks>
/// Se identifica por <see cref="PacsId"/> cuando el nodo lo reporta. Un nodo anterior a la
/// 1.6 solo manda el AE del PACS principal; si ese AE no corresponde a ningún PACS del Hub,
/// la entrega queda con <see cref="PacsId"/> nulo y se identifica por
/// <see cref="PacsAeTitle"/>.
/// </remarks>
public sealed class StudyPacsDelivery : Entity<string>
{
    public string StudyId { get; private set; } = default!;

    /// <summary>Id del <c>PacsServer</c> del Hub; nulo si solo se conoce el AE.</summary>
    public string? PacsId { get; private set; }

    /// <summary>
    /// AE del PACS al momento del envío. Se copia porque el PACS puede renombrarse o
    /// borrarse después, y el registro debe seguir diciendo a dónde fue.
    /// </summary>
    public string? PacsAeTitle { get; private set; }

    /// <summary>Nodo que hizo el último envío a este destino.</summary>
    public string? NodeId { get; private set; }

    public StudyPacsStatus Status { get; private set; }
    public int Attempts { get; private set; }

    /// <summary>
    /// Error de transporte o estado DICOM del último intento. Nunca el dataset ni
    /// identificadores del paciente.
    /// </summary>
    public string? LastError { get; private set; }

    public DateTime? SentAt { get; private set; }

    private StudyPacsDelivery() { }

    internal static StudyPacsDelivery Create(string studyId, string? pacsId, string? pacsAeTitle)
    {
        if (string.IsNullOrWhiteSpace(pacsId) && string.IsNullOrWhiteSpace(pacsAeTitle))
            throw new ArgumentException("A PACS delivery needs a PACS id or an AE title.");

        return new StudyPacsDelivery
        {
            Id = IdGenerator.NewId(),
            StudyId = studyId,
            PacsId = Normalize(pacsId),
            PacsAeTitle = Normalize(pacsAeTitle),
            Status = StudyPacsStatus.Queued,
        };
    }

    /// <summary>¿Es esta la entrega al destino que describe el reporte?</summary>
    internal bool Matches(string? pacsId, string? pacsAeTitle)
    {
        pacsId = Normalize(pacsId);
        if (pacsId is not null && PacsId is not null)
            return string.Equals(PacsId, pacsId, StringComparison.Ordinal);

        // Sin id en alguno de los dos lados, el AE es la única identidad común.
        pacsAeTitle = Normalize(pacsAeTitle);
        return pacsAeTitle is not null
            && string.Equals(PacsAeTitle, pacsAeTitle, StringComparison.OrdinalIgnoreCase);
    }

    internal void Requeue()
    {
        Status = StudyPacsStatus.Queued;
        LastError = null;
        UpdatedAt = DateTime.UtcNow;
    }

    internal void Apply(PacsDeliveryReport report, string? nodeId)
    {
        // Un nodo viejo nunca manda el id: si este reporte sí lo trae, se completa.
        PacsId ??= Normalize(report.PacsId);
        PacsAeTitle = Normalize(report.PacsAeTitle) ?? PacsAeTitle;
        NodeId = Normalize(nodeId) ?? NodeId;

        switch (report.Status)
        {
            case StudyPacsStatus.Sending:
                Attempts++;
                break;

            case StudyPacsStatus.Sent:
                // Un reporte final sin el "Sending" previo sigue siendo un intento.
                Attempts = Math.Max(Attempts, 1);
                SentAt = report.SentAt ?? DateTime.UtcNow;
                LastError = null;
                break;

            case StudyPacsStatus.Failed:
                Attempts = Math.Max(Attempts, 1);
                LastError = report.Error ?? "PACS send failed";
                break;

            case StudyPacsStatus.Queued:
                LastError = null;
                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(report), report.Status, "Unsupported PACS delivery status.");
        }

        Status = report.Status;
        UpdatedAt = DateTime.UtcNow;
    }

    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>Resultado de un destino, tal como lo reporta el nodo.</summary>
public sealed record PacsDeliveryReport(
    string? PacsId,
    string? PacsAeTitle,
    StudyPacsStatus Status,
    string? Error = null,
    DateTime? SentAt = null);
