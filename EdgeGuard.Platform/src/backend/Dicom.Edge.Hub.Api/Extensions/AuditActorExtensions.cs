using System.Security.Claims;
using Dicom.Edge.Diagnostics.Correlation;
using Dicom.Edge.Hub.Application.Nodes;
using Microsoft.AspNetCore.Mvc;

namespace Dicom.Edge.Hub.Api.Extensions;

public static class AuditActorExtensions
{
    /// <summary>
    /// Quién hace la petición, para la auditoría: el usuario del JWT y el correlation id
    /// que el middleware de diagnóstico abrió para esta petición.
    /// </summary>
    /// <remarks>
    /// Los claims propios (<c>userId</c>, <c>userName</c>) los emite JwtTokenService; los
    /// estándar quedan de respaldo por si el mapeo de claims entrantes los renombra.
    /// </remarks>
    public static AuditActor CurrentAuditActor(this ControllerBase controller) => new(
        controller.User.FindFirst("userId")?.Value
            ?? controller.User.FindFirst(ClaimTypes.NameIdentifier)?.Value,
        controller.User.FindFirst("userName")?.Value
            ?? controller.User.Identity?.Name,
        CorrelationScope.CurrentCorrelationId ?? controller.HttpContext?.TraceIdentifier);
}
