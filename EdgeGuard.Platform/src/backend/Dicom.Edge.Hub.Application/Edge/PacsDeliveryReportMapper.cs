using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Domain.Aggregates.Studies;
using Dicom.Edge.Models.Enums;

namespace Dicom.Edge.Hub.Application.Edge;

/// <summary>
/// Traduce el aviso de estado de PACS del nodo a un reporte por destino (ADR-003).
/// </summary>
/// <remarks>
/// Separado de <c>EdgeNodeService</c> para probar la compatibilidad con nodos anteriores a la
/// 1.6 sin montar sus catorce dependencias.
/// </remarks>
internal static class PacsDeliveryReportMapper
{
    /// <summary>
    /// Devuelve <c>null</c> si algún estado no se reconoce, y una lista vacía si el aviso no
    /// identifica ningún destino.
    /// </summary>
    /// <param name="resolvePacsIdByAeTitle">
    /// Resuelve el AE de un nodo viejo, que no manda <c>Destinations</c>, al id de un PACS del
    /// Hub. Si no lo encuentra, la entrega queda identificada solo por el AE.
    /// </param>
    public static async Task<IReadOnlyList<PacsDeliveryReport>?> MapAsync(
        StudyPacsStatusNotifyRequest request,
        Func<string, CancellationToken, Task<string?>> resolvePacsIdByAeTitle,
        CancellationToken ct)
    {
        if (request.Destinations is { Count: > 0 } destinations)
        {
            var reports = new List<PacsDeliveryReport>(destinations.Count);
            foreach (var d in destinations)
            {
                var status = ToPacsStatus(d.Status);
                if (status is null) return null;
                if (string.IsNullOrWhiteSpace(d.PacsId) && string.IsNullOrWhiteSpace(d.AeTitle))
                    continue;

                reports.Add(new PacsDeliveryReport(
                    d.PacsId, d.AeTitle, status.Value, d.Error,
                    d.SentAt is { } sentAt ? DateTime.SpecifyKind(sentAt, DateTimeKind.Utc) : null));
            }
            return reports;
        }

        var legacyStatus = ToPacsStatus(request.Status);
        if (legacyStatus is null) return null;
        if (string.IsNullOrWhiteSpace(request.TargetPacsAeTitle)) return [];

        var aeTitle = request.TargetPacsAeTitle.Trim();
        var pacsId = await resolvePacsIdByAeTitle(aeTitle, ct);
        return
        [
            new PacsDeliveryReport(
                pacsId, aeTitle, legacyStatus.Value,
                legacyStatus == StudyPacsStatus.Failed ? request.Error ?? "PACS send failed" : null),
        ];
    }

    /// <summary>El nodo habla con su propio enum (<see cref="StudyStatus"/>); el Hub con el eje de PACS.</summary>
    private static StudyPacsStatus? ToPacsStatus(string status) => status switch
    {
        nameof(StudyStatus.Sending) => StudyPacsStatus.Sending,
        nameof(StudyStatus.SentToPacs) => StudyPacsStatus.Sent,
        nameof(StudyStatus.Failed) => StudyPacsStatus.Failed,
        _ => null,
    };
}
