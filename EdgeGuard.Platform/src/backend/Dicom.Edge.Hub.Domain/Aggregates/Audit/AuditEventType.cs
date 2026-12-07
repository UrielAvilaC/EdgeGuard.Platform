namespace Dicom.Edge.Hub.Domain.Aggregates.Audit;

/// <summary>
/// Classification of hub audit events.
/// </summary>
public enum AuditEventType
{
    StudyReceived,
    StudyStatusChanged,
    StudySentToPacs,
    StudyFailed,
    NodeRegistered,
    NodeHeartbeat,
    NodeStatusChanged,
    HealthCheckReceived,
    SettingChanged,
    WhatsAppNotificationSent,
    WhatsAppNotificationFailed,
    WhatsAppNotificationSkipped,
    WhatsAppTemplateCreated,
    WhatsAppTemplateUpdated,
    WhatsAppTemplateDeleted,
    WhatsAppAutoSendRuleChanged,
    WhatsAppManualSendRequested,
    PatientContactUpdatedFromHl7,
    DomainEvent,
    UserAction,
    SystemEvent,
    NodeConfigChanged,
    NodeConfigPushed,
    NodeConfigAcknowledged,
    NodeConfigPushFailed,

    // Se guarda como texto (HubAuditLogConfiguration), así que agregar un valor no
    // necesita migración.
    NodePacsAssignmentChanged,

    // Identity & Security
    LoginSuccess,
    LoginFailed,
    AccountLocked,
    AccountUnlocked,
    PasswordChanged,
    TokenRevoked,
    PermissionDenied,
    UserCreated,
    UserDeactivated,
    RoleAssigned,
    RoleRemoved
}
