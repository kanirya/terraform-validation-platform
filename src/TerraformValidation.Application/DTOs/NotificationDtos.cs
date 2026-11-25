namespace TerraformValidation.Application.DTOs;

public record NotificationEvent(
    string EventType,
    string Title,
    string Message,
    string ResourceType,
    Guid ResourceId,
    Guid? WorkspaceId,
    Guid? OrganizationId
);

public record EnhancedWebhookPayload(
    string EventType,
    DateTime Timestamp,
    Guid WebhookId,
    WebhookPayloadData Payload
);

public record WebhookPayloadData(
    Guid? WorkspaceId,
    string? WorkspaceName,
    Guid? OrganizationId,
    string? OrganizationName,
    Guid? RunId,
    string? RunStatus,
    string? Environment
);

public record WebhookUpdateRequest(
    string? Url,
    string? Secret,
    List<string>? Events,
    bool? Active
);

public record PagedResult<T>(
    List<T> Items,
    int TotalCount,
    int Page,
    int PageSize
);
