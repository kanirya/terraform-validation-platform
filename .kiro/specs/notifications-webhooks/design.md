# Design Document: Notifications & Webhooks

## Overview

This design extends the existing Terraform Cloud platform with three capabilities:

1. **In-app notifications** — A `NotificationService` creates per-user notification records when run/workspace events fire. Notifications are pushed in real-time via a new user-scoped SSE channel (extending the existing Redis pub/sub + `RedisEventPublisher` pattern) and displayed through a `NotificationBell` + `NotificationDropdown` in the `TopHeader`.

2. **Enhanced webhook delivery** — The existing `WebhookManager` / `WebhookDeliveryWorker` pipeline is extended with HMAC-SHA256 payload signing, structured payloads with org/workspace context, exponential-backoff retries (1s → 5s → 30s, 3 attempts), scope-based registration (workspace or organization), and a delivery log API with pagination.

3. **Notification preferences** — A per-user preference map (`eventType → enabled`) controls which events generate in-app notifications. All event types default to enabled for new users.

### Key Design Decisions

- **Reuse Redis pub/sub for user notifications**: The platform already uses Redis pub/sub for run-scoped SSE (`run:{runId}` channels). We add a `notifications:{userId}` channel for per-user real-time delivery, keeping the same `RedisEventPublisher` pattern.
- **Extend, don't replace**: `WebhookRegistration` gains `scope`/`scopeId` fields. `WebhookDelivery` gains a `requestPayload` field. The `IWebhookManager` interface gets new methods for update, delivery listing, and HMAC signing.
- **Notification fan-out in background**: When a pipeline event fires, the `NotificationService` resolves workspace access (via existing team/workspace access tables), filters by user preferences, bulk-inserts notifications, and publishes to each user's SSE channel. This runs asynchronously to avoid blocking the pipeline.
- **Frontend polling fallback**: If SSE disconnects after 3 retries, the `NotificationBell` falls back to polling `GET /api/v1/notifications?unreadOnly=true` every 30 seconds.

## Architecture

```mermaid
flowchart TD
    subgraph Backend
        PO[PipelineOrchestrator] -->|run events| NS[NotificationService]
        PO -->|webhook events| WM[WebhookManager]
        NS -->|resolve access| DB[(PostgreSQL)]
        NS -->|check prefs| NPS[NotificationPreferenceService]
        NS -->|store notification| DB
        NS -->|publish| Redis[(Redis Pub/Sub)]
        WM -->|enqueue| Redis
        WDW[WebhookDeliveryWorker] -->|dequeue & deliver| Redis
        WDW -->|HMAC sign| HMAC[HmacSigner]
        WDW -->|record delivery| DB
        SSE_C[NotificationSSEController] -->|subscribe notifications:{userId}| Redis
    end

    subgraph Frontend
        TH[TopHeader] --> NB[NotificationBell]
        NB --> ND[NotificationDropdown]
        NB -->|SSE| SSE_C
        NB -->|fallback poll| API[NotificationsController]
        SP[SettingsPage] --> WS[WebhooksSection]
        WS --> WH_API[WebhooksController]
        SP --> NP[NotificationPreferencesSection]
        NP --> NP_API[NotificationPreferencesController]
    end
```

## Components and Interfaces

### Backend Services

#### INotificationService (new)
```csharp
public interface INotificationService
{
    Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default);
    Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, CancellationToken ct = default);
    Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default);
    Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default);
    Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default);
}
```

#### INotificationPreferenceService (new)
```csharp
public interface INotificationPreferenceService
{
    Task<Dictionary<string, bool>> GetPreferencesAsync(Guid userId, CancellationToken ct = default);
    Task UpdatePreferencesAsync(Guid userId, Dictionary<string, bool> preferences, CancellationToken ct = default);
}
```

#### IWebhookManager (extended)
```csharp
public interface IWebhookManager
{
    // Existing
    Task<Guid> RegisterAsync(WebhookRegistration webhook, CancellationToken ct = default);
    Task UnregisterAsync(Guid webhookId, CancellationToken ct = default);
    Task<List<WebhookRegistration>> ListWebhooksAsync(WebhookFilters? filters = null, CancellationToken ct = default);
    Task DispatchAsync(WebhookEvent webhookEvent, CancellationToken ct = default);

    // New
    Task<WebhookRegistration?> GetByIdAsync(Guid webhookId, CancellationToken ct = default);
    Task UpdateAsync(Guid webhookId, WebhookUpdateRequest request, CancellationToken ct = default);
    Task<PagedResult<WebhookDelivery>> GetDeliveriesAsync(Guid webhookId, int page, int pageSize, CancellationToken ct = default);
}
```

#### IHmacSigner (new)
```csharp
public interface IHmacSigner
{
    string Sign(string payload, string secret);
    bool Verify(string payload, string secret, string signature);
}
```

### API Controllers

#### NotificationsController (new)
| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/v1/notifications` | List notifications for current user (query: `limit`, `unreadOnly`) |
| GET | `/api/v1/notifications/unread-count` | Get unread count |
| PUT | `/api/v1/notifications/{id}/read` | Mark single notification as read |
| PUT | `/api/v1/notifications/read-all` | Mark all as read |

#### NotificationEventsController (new SSE endpoint)
| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/v1/notifications/stream` | SSE stream for current user's notifications |

#### NotificationPreferencesController (new)
| Method | Route | Description |
|--------|-------|-------------|
| GET | `/api/v1/notification-preferences` | Get current user's preferences |
| PUT | `/api/v1/notification-preferences` | Update current user's preferences |

#### WebhooksController (extended)
| Method | Route | Description |
|--------|-------|-------------|
| POST | `/api/v1/webhooks` | Register webhook (with scope/scopeId) |
| GET | `/api/v1/webhooks` | List webhooks (query: `scope`, `scopeId`) |
| GET | `/api/v1/webhooks/{id}` | Get webhook by id |
| PUT | `/api/v1/webhooks/{id}` | Update webhook |
| DELETE | `/api/v1/webhooks/{id}` | Delete webhook |
| GET | `/api/v1/webhooks/{id}/deliveries` | List deliveries (query: `page`, `pageSize`) |

### Frontend Components

#### NotificationBell (new)
- Renders the 🔔 icon in `TopHeader` with an unread count badge
- Connects to `/api/v1/notifications/stream` via `useNotificationSSE` hook
- Falls back to polling `/api/v1/notifications/unread-count` every 30s on SSE failure
- Badge hidden when count is 0, shows "99+" when count > 99

#### NotificationDropdown (new)
- Opens on bell click, closes on outside click
- Fetches 20 most recent notifications via React Query
- Unread items have a blue indicator dot
- Click navigates to resource (run detail or workspace detail)
- "Mark all as read" button at top

#### WebhooksSection (new, in SettingsPage)
- Table of webhook registrations for current org
- Add/Edit modal with URL, secret, event type multi-select, scope picker
- Delete with confirmation
- "Deliveries" link per webhook opens delivery log

#### DeliveryLogModal (new)
- Paginated table of deliveries for a webhook
- Shows event type, status badge, HTTP code, attempt count, timestamp
- Expandable row to show full request payload

#### NotificationPreferencesSection (new)
- Toggle switches for each event type
- Accessible from notification dropdown link or settings page

## Data Models

### Notification (new entity)
```csharp
public class Notification
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string EventType { get; set; } = null!;       // "run:started", "run:completed", etc.
    public string Title { get; set; } = null!;
    public string Message { get; set; } = null!;
    public string ResourceType { get; set; } = null!;     // "run", "workspace"
    public Guid ResourceId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
}
```

### NotificationPreference (new entity)
```csharp
public class NotificationPreference
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string EventType { get; set; } = null!;
    public bool Enabled { get; set; } = true;
}
```

### WebhookRegistration (extended)
```csharp
// Existing fields remain. New fields added:
public class WebhookRegistration
{
    // ... existing: Id, Url, Secret, Events, Environment, ProjectId, Active, CreatedAt, UpdatedAt
    public string Scope { get; set; } = "workspace";     // "workspace" or "organization"
    public Guid? ScopeId { get; set; }                    // workspaceId or organizationId
    public Guid? OrganizationId { get; set; }             // for org-scoped webhooks
}
```

### WebhookDelivery (extended)
```csharp
// Existing fields remain. New field added:
public class WebhookDelivery
{
    // ... existing: Id, WebhookId, EventId, EventType, Attempt, Status, HttpStatus, NextRetryAt, Error, CreatedAt
    public string? RequestPayload { get; set; }           // JSON payload sent
}
```

### WebhookPayload (enhanced DTO)
```csharp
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
```

### NotificationEvent (internal DTO)
```csharp
public record NotificationEvent(
    string EventType,
    string Title,
    string Message,
    string ResourceType,
    Guid ResourceId,
    Guid? WorkspaceId,
    Guid? OrganizationId
);
```

### PagedResult (generic)
```csharp
public record PagedResult<T>(
    List<T> Items,
    int TotalCount,
    int Page,
    int PageSize
);
```


## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Notification fan-out targets correct recipients

*For any* event type, workspace, set of users with varying workspace access, and set of user notification preferences, the set of users who receive a notification SHALL equal the intersection of users who have access to the workspace AND have the corresponding event type preference enabled.

**Validates: Requirements 1.1, 1.2, 1.3, 1.4, 1.5, 1.6**

### Property 2: Notification field completeness

*For any* notification event, the created notification record SHALL have non-default values for all required fields: id, userId, eventType, title, message, resourceType, resourceId, workspaceId, isRead (defaulting to false), and createdAt.

**Validates: Requirements 1.7**

### Property 3: Badge display correctness

*For any* non-negative integer unread count, the badge display function SHALL return: hidden when count is 0, the string "99+" when count exceeds 99, and the exact numeric string for all other values.

**Validates: Requirements 3.1, 3.2, 3.3**

### Property 4: Notification list sort and limit

*For any* list of notifications belonging to a user, the `GetNotifications` query SHALL return at most 20 items sorted by createdAt in descending order, and every returned notification SHALL belong to the requesting user.

**Validates: Requirements 4.1**

### Property 5: Notification navigation URL generation

*For any* notification with a resourceType of "run" and a valid resourceId and workspaceId, the generated navigation URL SHALL contain the workspaceId and runId path segments. *For any* notification with a resourceType of "workspace", the URL SHALL contain the workspaceId path segment.

**Validates: Requirements 4.3**

### Property 6: Mark all as read

*For any* user with a mix of read and unread notifications, after calling `MarkAllAsRead`, every notification belonging to that user SHALL have `isRead` set to true, and notifications belonging to other users SHALL remain unchanged.

**Validates: Requirements 4.6**

### Property 7: Webhook registration round-trip

*For any* valid webhook registration (valid HTTP/HTTPS URL, non-empty secret, non-empty events list, valid scope and scopeId), registering the webhook then retrieving it by id SHALL return a webhook with matching url, secret, events, scope, scopeId, and active status. Updating any of those fields then retrieving SHALL reflect the updated values.

**Validates: Requirements 5.1, 5.7**

### Property 8: Webhook URL validation rejects invalid URLs

*For any* string that is not a valid HTTP or HTTPS URL (including empty strings, strings without a scheme, and strings with non-HTTP schemes), attempting to register a webhook with that URL SHALL produce a validation error.

**Validates: Requirements 5.2, 5.3**

### Property 9: Webhook scope filtering

*For any* set of webhook registrations with varying scopes and scopeIds, listing webhooks filtered by a specific scope and scopeId SHALL return exactly the webhooks that match both the scope and scopeId, and no others.

**Validates: Requirements 5.6**

### Property 10: Organization-scoped webhook fires for all org workspaces

*For any* webhook registered with scope "organization" and a given organizationId, and *for any* workspace event originating from a workspace within that organization, the webhook SHALL be included in the set of webhooks to dispatch.

**Validates: Requirements 5.9**

### Property 11: HMAC-SHA256 signing round-trip

*For any* JSON payload string and *any* non-empty secret string, computing the HMAC-SHA256 signature using `HmacSigner.Sign(payload, secret)` and then verifying with `HmacSigner.Verify(payload, secret, signature)` SHALL return true. Additionally, verifying with a different secret or a modified payload SHALL return false.

**Validates: Requirements 6.2, 6.6**

### Property 12: Webhook payload contains all required fields

*For any* webhook event with event-specific data, the serialized JSON payload SHALL contain the fields: eventType, timestamp, webhookId, and a payload object containing workspaceId, workspaceName, organizationId, and organizationName. For run events, the payload object SHALL additionally contain runId, runStatus, and environment.

**Validates: Requirements 6.1**

### Property 13: Retry decision correctness

*For any* HTTP status code, the retry decision function SHALL return "retry" for status codes >= 400 and for network timeouts, and SHALL return "stop" for status codes in the 2xx range. *For any* delivery where a retry attempt succeeds with a 2xx response, no further retry attempts SHALL be scheduled.

**Validates: Requirements 7.1, 7.4**

### Property 14: Delivery attempt recording completeness

*For any* webhook delivery attempt, the recorded `WebhookDelivery` entry SHALL have non-null values for: webhookId, eventId, attempt (>= 1), status, and createdAt. If the attempt received an HTTP response, httpStatus SHALL be populated.

**Validates: Requirements 7.5**

### Property 15: Delivery log filtering and sorting

*For any* set of webhook deliveries across multiple webhooks, querying deliveries filtered by a specific webhookId SHALL return only deliveries belonging to that webhook, sorted by createdAt in descending order.

**Validates: Requirements 8.1**

### Property 16: Delivery pagination bounds

*For any* total delivery count, page number (>= 1), and pageSize (>= 1), the paginated result SHALL return at most `pageSize` items, the `TotalCount` SHALL equal the total number of matching deliveries, and the items SHALL correspond to the correct offset window.

**Validates: Requirements 8.4**

### Property 17: Notification preference round-trip

*For any* user and *any* map of event types to boolean values, storing the preferences then retrieving them SHALL produce an equivalent map. Updating a subset of preferences then retrieving SHALL reflect the updates while preserving unchanged preferences.

**Validates: Requirements 9.1, 9.3**

## Error Handling

| Scenario | Behavior |
|----------|----------|
| SSE connection drops | Frontend reconnects with exponential backoff (1s, 2s, 4s) up to 3 retries, then falls back to polling every 30s |
| Webhook delivery HTTP >= 400 | Retry up to 3 times with backoff (1s, 5s, 30s). After 3 failures, mark delivery as "failed" |
| Webhook delivery network timeout | Treated same as HTTP error — triggers retry logic |
| Invalid webhook URL on registration | Return 400 with descriptive message |
| Empty events list on registration | Return 400 with descriptive message |
| Notification creation fails for one user | Log error, continue creating notifications for remaining users (partial failure tolerance) |
| Redis pub/sub unavailable | Notifications still stored in PostgreSQL; SSE delivery degrades gracefully, polling fallback still works |
| Unauthorized access to notifications | Return 403; notifications are strictly scoped to the authenticated user |
| Webhook secret missing on delivery | Skip HMAC signing, log warning (defensive — should not happen with validation) |
| Pagination out of bounds | Return empty items list with correct totalCount |

## Testing Strategy

### Property-Based Tests (FsCheck for .NET)

Property-based testing is appropriate for this feature because it contains significant pure logic:
- Notification fan-out filtering (set intersection logic)
- HMAC signing/verification (cryptographic round-trip)
- Badge display formatting (input → output mapping)
- Webhook validation (input classification)
- Pagination arithmetic
- Preference storage round-trip

**Library**: FsCheck.Xunit (already available in the project's test infrastructure)
**Configuration**: Minimum 100 iterations per property test
**Tag format**: `Feature: notifications-webhooks, Property {number}: {title}`

Each correctness property (1–17) maps to a single property-based test. Key generators:
- `Arb<NotificationEvent>`: random event types, titles, resource types/ids
- `Arb<UserAccessSet>`: random sets of users with random workspace access and preferences
- `Arb<WebhookRegistration>`: random valid/invalid URLs, event lists, scopes
- `Arb<string * string>` for HMAC payload/secret pairs
- `Arb<int>` for unread counts, page numbers, page sizes

### Unit Tests (xUnit)

Focus on specific examples and edge cases not covered by properties:
- SSE reconnection behavior (2.3)
- Polling fallback activation (2.4)
- Badge increment on SSE event (3.4)
- Mark single notification as read (4.4)
- Dropdown close on outside click (4.7)
- Specific backoff intervals: 1s, 5s, 30s (7.2)
- Delivery status transitions: pending → delivered, pending → failed (7.3)
- Default preferences for new users (9.2)
- Role-based webhook section visibility (10.1)
- UI form interactions for webhook CRUD (10.3–10.6)

### Integration Tests

- End-to-end notification flow: pipeline event → notification created → SSE delivery → badge update
- Webhook dispatch: event → Redis queue → worker dequeue → HTTP POST with signed payload → delivery recorded
- Preference update → subsequent notification creation respects new preferences
- Webhook CRUD via API endpoints with database verification
