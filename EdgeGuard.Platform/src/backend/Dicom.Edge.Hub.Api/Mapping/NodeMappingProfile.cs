using Dicom.Edge.Contracts.Hub;
using Dicom.Edge.Hub.Domain.Aggregates.HealthChecks;
using Dicom.Edge.Hub.Domain.Aggregates.Nodes;
using Dicom.Edge.Hub.Domain.ValueObjects;

namespace Dicom.Edge.Hub.Api.Mapping;

/// <summary>
/// Mapping profile for <see cref="Node"/> ↔ <see cref="NodeDto"/>
/// and <see cref="NodePacsAssignment"/> ↔ <see cref="NodePacsAssignmentDto"/>.
/// </summary>
public static class NodeMappingProfile
{
    public static NodeDto ToDto(this Node entity) => new()
    {
        Id = entity.Id,
        Name = entity.Name,
        AeTitle = entity.AeTitle.Value,
        IpAddress = entity.IpAddress,
        Port = entity.Port,
        ApiEndpoint = entity.ApiEndpoint,
        Location = entity.Location,
        FacilityName = entity.FacilityName,
        Status = entity.Status.ToString(),
        IsEnabled = entity.IsEnabled,
        LastHeartbeatAt = entity.LastHeartbeatAt,
        HealthCheckIntervalSeconds = entity.HealthCheckIntervalSeconds,
        StorageLimitMb = entity.StorageLimitMb,
        StorageDicomMb = entity.StorageDicomMb,
        StorageDatabaseMb = entity.StorageDatabaseMb,
        StorageVolumeFreeMb = entity.StorageVolumeFreeMb,
        StorageVolumeTotalMb = entity.StorageVolumeTotalMb,
        StorageMeasuredAt = entity.StorageMeasuredAt,
        StorageLimitAppliedMb = entity.StorageLimitAppliedMb,
        ConfigAppliedVersion = entity.ConfigAppliedVersion,
        ConfigAppliedAt = entity.ConfigAppliedAt,
        TotalStudiesReceived = entity.TotalStudiesReceived,
        TotalStudiesSent = entity.TotalStudiesSent,
        ErrorsLast24Hours = entity.ErrorsLast24Hours,
        CreatedAt = entity.CreatedAt,
        UpdatedAt = entity.UpdatedAt,
        // Solo las vigentes: las desvinculadas se pintaban como filas "Inactivo" con el
        // nombre y el C-ECHO del PACS vivo, y parecían duplicados. Su rastro está en la
        // auditoría.
        PacsAssignments = entity.GetActivePacsAssignments().Select(a => a.ToDto()).ToList()
    };

    public static NodePacsAssignmentDto ToDto(this NodePacsAssignment entity) => new()
    {
        Id = entity.Id,
        PacsId = entity.PacsId,
        IsActive = entity.IsActive,
        InheritedFromHub = entity.InheritedFromHub,
        AssignedAt = entity.AssignedAt,
        CEchoIntervalSeconds = entity.CEchoIntervalSeconds,
        LastCEchoAt = entity.LastCEchoAt,
        LastCEchoSuccess = entity.LastCEchoSuccess,
        LastCEchoLatencyMs = entity.LastCEchoLatencyMs,
        LastCEchoError = entity.LastCEchoError,
        LastCEchoErrorReason = entity.LastCEchoErrorReason
    };

    public static Node ToEntity(this CreateNodeRequest dto) =>
        Node.Create(
            dto.Name,
            AeTitle.Create(dto.AeTitle),
            dto.IpAddress,
            dto.Port,
            dto.ApiEndpoint,
            dto.Location,
            dto.FacilityName,
            dto.HealthCheckIntervalSeconds);

    public static NodeTelemetryDto ToDto(this NodeTelemetryRecord r) => new()
    {
        Id                        = r.Id,
        NodeId                    = r.NodeId,
        ReportedAt                = r.ReportedAt,
        PeriodStart               = r.PeriodStart,
        PeriodEnd                 = r.PeriodEnd,
        TotalAssociations         = r.TotalAssociations,
        AcceptedAssociations      = r.AcceptedAssociations,
        RejectedAssociations      = r.RejectedAssociations,
        AbortedAssociations       = r.AbortedAssociations,
        TotalImagesReceived       = r.TotalImagesReceived,
        CompletedStudies          = r.CompletedStudies,
        TotalBytesReceived        = r.TotalBytesReceived,
        AverageReceptionDurationMs = r.AverageReceptionDurationMs,
        AverageThroughputMbps     = r.AverageThroughputMbps,
    };
}
