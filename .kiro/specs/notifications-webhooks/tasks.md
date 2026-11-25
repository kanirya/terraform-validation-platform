# Implementation Plan: Notifications & Webhooks

## Overview

This plan implements the Notifications & Webhooks feature in three layers: (1) backend domain entities, services, and API controllers for notifications, notification preferences, HMAC signing, and enhanced webhook delivery; (2) integration with the existing PipelineOrchestrator to fire notification and webhook events on run/workspace state changes; (3) frontend components for the notification bell, dropdown, webhook management UI, delivery log, and notification preferences. The existing `WebhookRegistration`, `WebhookDelivery`, `WebhooksController`, and `IWebhookManager` are extended rather than replaced.

## Tasks

- [ ] 1. Create domain entities and DTOs for notifications
  - [x] 1.1 Create the `Notification` entity in `src/TerraformValidation.Domain/Entities/Notification.cs`
    - Fields: Id, UserId, EventType, Title, Message, ResourceType, ResourceId, WorkspaceId, IsRead, CreatedAt
    - _Requirements: 1.7_
  - [ ] 1.2 Create the `NotificationPreference` entity in `src/TerraformValidation.Domain/Entities/NotificationPreference.cs`
    - Fields: Id, UserId, EventType, Enabled (default true)
    - _Requirements: 9.1_
  - [ ] 1.3 Extend `WebhookRegistration` entity with `Scope`, `ScopeId`, and `OrganizationId` fields
    - Add properties to `src/TerraformValidation.Domain/Entities/WebhookRegistration.cs`
    - _Requirements: 5.1, 5.9_
  - [ ] 1.4 Extend `WebhookDelivery` entity with `RequestPayload` field
    - Add property to `src/TerraformValidation.Domain/Entities/WebhookDelivery.cs`
    - _Requirements: 8.3_
  - [ ] 1.5 Create DTOs: `NotificationEvent`, `EnhancedWebhookPayload`, `WebhookPayloadData`, `WebhookUpdateRequest`, `PagedResult<T>` in `src/TerraformValidation.Application/DTOs/`
    - _Requirements: 6.1, 5.7, 8.4_

- [ ] 2. Create EF Core configurations and register DbSets
  - [ ] 2.1 Create `NotificationConfiguration.cs` and `NotificationPreferenceConfiguration.cs` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/`
    - Configure table names, indexes (UserId + IsRead, UserId + EventType)
    - _Requirements: 1.7, 9.1_
  - [ ] 2.2 Update `WebhookRegistrationConfiguration` for new Scope/ScopeId columns and update `WebhookDeliveryConfiguration` for RequestPayload column
    - _Requirements: 5.1, 8.3_
  - [ ] 2.3 Register `Notification` and `NotificationPreference` DbSets in `PlatformDbContext`
    - _Requirements: 1.7, 9.1_

- [ ] 3. Implement HMAC signing service
  - [ ] 3.1 Create `IHmacSigner` interface in `src/TerraformValidation.Application/Interfaces/IHmacSigner.cs`
    - Methods: `string Sign(string payload, string secret)`, `bool Verify(string payload, string secret, string signature)`
    - _Requirements: 6.2, 6.6_
  - [ ] 3.2 Implement `HmacSigner` in `src/TerraformValidation.Infrastructure/Services/HmacSigner.cs`
    - Use `System.Security.Cryptography.HMACSHA256` to compute hex-encoded signature
    - _Requirements: 6.2, 6.6_
  - [ ]* 3.3 Write property test for HMAC signing round-trip
    - **Property 11: HMAC-SHA256 signing round-trip**
    - **Validates: Requirements 6.2, 6.6**

- [ ] 4. Checkpoint — Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 5. Implement NotificationPreferenceService
  - [ ] 5.1 Create `INotificationPreferenceService` interface in `src/TerraformValidation.Application/Interfaces/INotificationPreferenceService.cs`
    - Methods: `GetPreferencesAsync(Guid userId)`, `UpdatePreferencesAsync(Guid userId, Dictionary<string, bool> preferences)`
    - _Requirements: 9.1, 9.3, 9.4_
  - [ ] 5.2 Implement `NotificationPreferenceService` in `src/TerraformValidation.Infrastructure/Services/NotificationPreferenceService.cs`
    - Default all event types to enabled for new users (lazy initialization on first GET)
    - Supported event types: run:started, run:completed, run:failed, apply:completed, workspace:locked, workspace:unlocked
    - _Requirements: 9.1, 9.2, 9.3_
  - [ ]* 5.3 Write property test for notification preference round-trip
    - **Property 17: Notification preference round-trip**
    - **Validates: Requirements 9.1, 9.3**

- [ ] 6. Implement NotificationService
  - [ ] 6.1 Create `INotificationService` interface in `src/TerraformValidation.Application/Interfaces/INotificationService.cs`
    - Methods: `CreateNotificationsForEventAsync`, `GetNotificationsAsync`, `GetUnreadCountAsync`, `MarkAsReadAsync`, `MarkAllAsReadAsync`
    - _Requirements: 1.1–1.7, 4.1, 4.4, 4.6_
  - [ ] 6.2 Implement `NotificationService` in `src/TerraformValidation.Infrastructure/Services/NotificationService.cs`
    - Resolve workspace access via TeamWorkspaceAccess + OrganizationMember tables
    - Filter recipients by notification preferences
    - Bulk-insert notifications
    - Publish to Redis `notifications:{userId}` channel per recipient
    - _Requirements: 1.1–1.7, 2.1_
  - [ ]* 6.3 Write property test for notification fan-out targeting
    - **Property 1: Notification fan-out targets correct recipients**
    - **Validates: Requirements 1.1, 1.2, 1.3, 1.4, 1.5, 1.6**
  - [ ]* 6.4 Write property test for notification field completeness
    - **Property 2: Notification field completeness**
    - **Validates: Requirements 1.7**
  - [ ]* 6.5 Write property test for notification list sort and limit
    - **Property 4: Notification list sort and limit**
    - **Validates: Requirements 4.1**
  - [ ]* 6.6 Write property test for mark all as read
    - **Property 6: Mark all as read**
    - **Validates: Requirements 4.6**

- [ ] 7. Extend IWebhookManager and WebhookManager
  - [ ] 7.1 Add new methods to `IWebhookManager`: `GetByIdAsync`, `UpdateAsync`, `GetDeliveriesAsync`
    - _Requirements: 5.6, 5.7, 8.4_
  - [ ] 7.2 Implement the new methods in the existing `WebhookManager` service
    - `GetByIdAsync`: retrieve by id
    - `UpdateAsync`: update url, secret, events, active status
    - `GetDeliveriesAsync`: paginated query filtered by webhookId, sorted by createdAt desc
    - _Requirements: 5.6, 5.7, 8.1, 8.4_
  - [ ] 7.3 Add webhook URL validation (must be valid HTTP/HTTPS, non-empty events list) in `RegisterAsync`
    - Return descriptive error messages for invalid input
    - _Requirements: 5.2, 5.3, 5.4_
  - [ ] 7.4 Implement scope-based webhook dispatch in `DispatchAsync`
    - For workspace events: match webhooks with scope "workspace" + matching scopeId, AND webhooks with scope "organization" + matching organizationId
    - _Requirements: 5.9_
  - [ ] 7.5 Integrate `IHmacSigner` into webhook delivery: sign payload, set X-Signature-256, X-Webhook-Event, X-Webhook-Delivery headers
    - Build `EnhancedWebhookPayload` with org/workspace context
    - Store `RequestPayload` on `WebhookDelivery`
    - _Requirements: 6.1, 6.2, 6.3, 6.4, 6.5, 7.5_
  - [ ] 7.6 Implement exponential backoff retry logic (1s, 5s, 30s — 3 attempts) in the delivery worker
    - Mark delivery as "delivered" on 2xx, "failed" after all retries exhausted
    - Record each attempt in WebhookDelivery table
    - _Requirements: 7.1, 7.2, 7.3, 7.4, 7.5_
  - [ ]* 7.7 Write property test for webhook registration round-trip
    - **Property 7: Webhook registration round-trip**
    - **Validates: Requirements 5.1, 5.7**
  - [ ]* 7.8 Write property test for webhook URL validation
    - **Property 8: Webhook URL validation rejects invalid URLs**
    - **Validates: Requirements 5.2, 5.3**
  - [ ]* 7.9 Write property test for webhook scope filtering
    - **Property 9: Webhook scope filtering**
    - **Validates: Requirements 5.6**
  - [ ]* 7.10 Write property test for org-scoped webhook dispatch
    - **Property 10: Organization-scoped webhook fires for all org workspaces**
    - **Validates: Requirements 5.9**
  - [ ]* 7.11 Write property test for webhook payload field completeness
    - **Property 12: Webhook payload contains all required fields**
    - **Validates: Requirements 6.1**
  - [ ]* 7.12 Write property test for retry decision correctness
    - **Property 13: Retry decision correctness**
    - **Validates: Requirements 7.1, 7.4**
  - [ ]* 7.13 Write property test for delivery attempt recording completeness
    - **Property 14: Delivery attempt recording completeness**
    - **Validates: Requirements 7.5**
  - [ ]* 7.14 Write property test for delivery log filtering and sorting
    - **Property 15: Delivery log filtering and sorting**
    - **Validates: Requirements 8.1**
  - [ ]* 7.15 Write property test for delivery pagination bounds
    - **Property 16: Delivery pagination bounds**
    - **Validates: Requirements 8.4**

- [ ] 8. Checkpoint — Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 9. Create backend API controllers
  - [ ] 9.1 Create `NotificationsController` in `src/TerraformValidation.Api/Controllers/NotificationsController.cs`
    - GET `/api/v1/notifications` — list notifications (query: limit, unreadOnly)
    - GET `/api/v1/notifications/unread-count` — get unread count
    - PUT `/api/v1/notifications/{id}/read` — mark single as read
    - PUT `/api/v1/notifications/read-all` — mark all as read
    - _Requirements: 4.1, 4.4, 4.5, 4.6_
  - [ ] 9.2 Create `NotificationEventsController` (SSE endpoint) in `src/TerraformValidation.Api/Controllers/NotificationEventsController.cs`
    - GET `/api/v1/notifications/stream` — SSE stream subscribing to Redis `notifications:{userId}` channel
    - Follow existing `EventsController` SSE pattern
    - _Requirements: 2.1, 2.2_
  - [ ] 9.3 Create `NotificationPreferencesController` in `src/TerraformValidation.Api/Controllers/NotificationPreferencesController.cs`
    - GET `/api/v1/notification-preferences` — get current user's preferences
    - PUT `/api/v1/notification-preferences` — update preferences
    - _Requirements: 9.4_
  - [ ] 9.4 Extend `WebhooksController` with new endpoints
    - GET `/api/v1/webhooks/{id}` — get webhook by id
    - PUT `/api/v1/webhooks/{id}` — update webhook
    - GET `/api/v1/webhooks/{id}/deliveries` — list deliveries with pagination (page, pageSize)
    - Add scope/scopeId query params to existing list endpoint
    - _Requirements: 5.6, 5.7, 5.8, 8.4_

- [ ] 10. Integrate notification events into PipelineOrchestrator
  - [ ] 10.1 Inject `INotificationService` into `PipelineOrchestrator`
    - Fire `NotificationEvent` at run status transitions: Running → "run:started", Success → "run:completed", Failed/TimedOut → "run:failed"
    - Fire "apply:completed" after successful apply operations
    - _Requirements: 1.1, 1.2, 1.3, 1.4_
  - [ ] 10.2 Update webhook dispatch to use `EnhancedWebhookPayload` with org/workspace context
    - Include workspaceId, workspaceName, organizationId, organizationName in payload
    - _Requirements: 6.1_
  - [ ]* 10.3 Write unit tests for PipelineOrchestrator notification integration
    - Verify correct event types fired at each status transition
    - _Requirements: 1.1, 1.2, 1.3, 1.4_

- [ ] 11. Register services in DI container
  - [ ] 11.1 Register `IHmacSigner`, `INotificationService`, `INotificationPreferenceService` in `Program.cs` or service registration extension
    - _Requirements: 6.2, 1.1, 9.1_

- [ ] 12. Checkpoint — Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [ ] 13. Implement frontend notification bell and dropdown
  - [ ] 13.1 Create `useNotificationSSE` hook in `packages/frontend/src/hooks/useNotificationSSE.ts`
    - Connect to `/api/v1/notifications/stream` SSE endpoint
    - Exponential backoff reconnect (1s, 2s, 4s) up to 3 retries
    - Fall back to polling `/api/v1/notifications/unread-count` every 30s on SSE failure
    - _Requirements: 2.1, 2.2, 2.3, 2.4_
  - [ ] 13.2 Add notification API functions to `packages/frontend/src/api/client.ts`
    - `getNotifications(limit?, unreadOnly?)`, `getUnreadCount()`, `markAsRead(id)`, `markAllAsRead()`
    - `getNotificationPreferences()`, `updateNotificationPreferences(prefs)`
    - Webhook API: `getWebhook(id)`, `updateWebhook(id, data)`, `getWebhookDeliveries(webhookId, page, pageSize)`, `registerWebhook(data)`
    - _Requirements: 4.1, 4.4, 4.5, 5.1, 5.7, 8.4, 9.4_
  - [ ] 13.3 Create `NotificationBell` component in `packages/frontend/src/components/common/NotificationBell.tsx`
    - Render 🔔 icon with unread count badge
    - Badge hidden when count is 0, shows "99+" when count > 99
    - Uses `useNotificationSSE` for real-time updates
    - _Requirements: 3.1, 3.2, 3.3, 3.4_
  - [ ]* 13.4 Write property test for badge display correctness
    - **Property 3: Badge display correctness**
    - **Validates: Requirements 3.1, 3.2, 3.3**
  - [ ] 13.5 Create `NotificationDropdown` component in `packages/frontend/src/components/common/NotificationDropdown.tsx`
    - Show 20 most recent notifications sorted by createdAt desc
    - Visually distinguish unread (blue dot indicator) from read
    - Click notification → navigate to resource (run detail or workspace detail)
    - Click notification → mark as read
    - "Mark all as read" button
    - Close on outside click
    - Link to notification preferences
    - _Requirements: 4.1, 4.2, 4.3, 4.4, 4.5, 4.6, 4.7, 9.5_
  - [ ]* 13.6 Write property test for notification navigation URL generation
    - **Property 5: Notification navigation URL generation**
    - **Validates: Requirements 4.3**
  - [ ] 13.7 Integrate `NotificationBell` into `TopHeader` component
    - Replace the existing static 🔔 button with the `NotificationBell` component
    - Wire `NotificationDropdown` to open on bell click
    - _Requirements: 3.1, 4.1_

- [ ] 14. Implement frontend webhook management UI
  - [ ] 14.1 Create `WebhooksSection` component in `packages/frontend/src/components/workspace/WebhooksSection.tsx`
    - Table of webhook registrations for current org (URL, events, active status, created date)
    - Visible only to users with "operator" or "admin" role
    - Add/Edit modal with URL, secret, event type multi-select, scope picker (workspace or organization)
    - Delete with confirmation dialog
    - "Deliveries" link per webhook
    - _Requirements: 10.1, 10.2, 10.3, 10.4, 10.5, 10.6_
  - [ ] 14.2 Create `DeliveryLogModal` component in `packages/frontend/src/components/workspace/DeliveryLogModal.tsx`
    - Paginated table of deliveries for a webhook
    - Show event type, status badge, HTTP code, attempt count, timestamp
    - Expandable row to show full request payload
    - _Requirements: 8.1, 8.2, 8.3_
  - [ ] 14.3 Integrate `WebhooksSection` into `SettingsPage`
    - Add "Webhooks" section below existing "VCS Providers" section
    - _Requirements: 10.1_

- [ ] 15. Implement frontend notification preferences UI
  - [ ] 15.1 Create `NotificationPreferencesSection` component in `packages/frontend/src/components/common/NotificationPreferencesSection.tsx`
    - Toggle switches for each event type (run:started, run:completed, run:failed, apply:completed, workspace:locked, workspace:unlocked)
    - Fetch and persist via notification preferences API
    - _Requirements: 9.1, 9.3, 9.4, 9.5_
  - [ ] 15.2 Integrate `NotificationPreferencesSection` into `SettingsPage`
    - Add "Notification Preferences" section
    - _Requirements: 9.5_

- [ ] 16. Final checkpoint — Ensure all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional and can be skipped for faster MVP
- Each task references specific requirements for traceability
- Checkpoints ensure incremental validation
- Property tests validate universal correctness properties from the design document (Properties 1–17)
- The existing `WebhookRegistration`, `WebhookDelivery`, `WebhooksController`, and `IWebhookManager` are extended in-place
- The existing `EventsController` SSE pattern is reused for the notification stream endpoint
- The existing `useSSE` hook pattern is adapted for the `useNotificationSSE` hook
