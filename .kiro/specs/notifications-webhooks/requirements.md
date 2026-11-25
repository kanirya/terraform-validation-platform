# Requirements Document

## Introduction

This feature adds a complete Notifications & Webhooks system to the Terraform Cloud platform. It covers three areas: (1) in-app notifications delivered in real-time via SSE so users see run lifecycle and workspace events as they happen, (2) outbound webhook delivery with HMAC-SHA256 signing, retry logic, and a delivery log, and (3) per-user and per-workspace/org notification preferences. The existing `WebhookRegistration`, `WebhookDelivery`, and `WebhookManager` infrastructure is extended rather than replaced.

## Glossary

- **Notification_Service**: The backend service responsible for creating, storing, and delivering in-app notifications to users.
- **Webhook_Engine**: The backend component that dispatches HTTP POST requests to registered webhook URLs, signs payloads, and manages retries. Extends the existing `WebhookManager`.
- **Notification_Bell**: The UI component in the top-right header that displays the unread notification count badge and opens the notification dropdown.
- **Notification_Dropdown**: The UI panel that appears when the Notification_Bell is clicked, showing recent notifications with read/unread state.
- **Notification_Preference_Service**: The backend service that stores and retrieves per-user notification preference settings.
- **Webhook_Registration_API**: The API endpoints for creating, updating, listing, and deleting webhook configurations at workspace or organization scope.
- **Delivery_Log**: The UI and API surface that shows the history of webhook delivery attempts including status, HTTP response code, and timestamps.
- **HMAC_Signer**: The component that computes HMAC-SHA256 signatures over webhook payloads using the webhook secret.
- **SSE_Channel**: The Server-Sent Events endpoint used to push real-time notification events to connected browser clients.
- **Pipeline_Orchestrator**: The existing run lifecycle service that triggers notification and webhook events at each stage transition.

## Requirements

### Requirement 1: In-App Notification Creation

**User Story:** As a platform user, I want to receive in-app notifications when important run and workspace events occur, so that I stay informed without polling.

#### Acceptance Criteria

1. WHEN a run transitions to the "Running" status, THE Notification_Service SHALL create a "run:started" notification for every user who has access to the workspace and has the "run:started" preference enabled.
2. WHEN a run transitions to the "Success" status, THE Notification_Service SHALL create a "run:completed" notification for every user who has access to the workspace and has the "run:completed" preference enabled.
3. WHEN a run transitions to the "Failed" or "TimedOut" status, THE Notification_Service SHALL create a "run:failed" notification for every user who has access to the workspace and has the "run:failed" preference enabled.
4. WHEN an apply operation completes with status "success", THE Notification_Service SHALL create an "apply:completed" notification for every user who has access to the workspace and has the "apply:completed" preference enabled.
5. WHEN a workspace IsLocked property changes from false to true, THE Notification_Service SHALL create a "workspace:locked" notification for every user who has access to the workspace and has the "workspace:locked" preference enabled.
6. WHEN a workspace IsLocked property changes from true to false, THE Notification_Service SHALL create a "workspace:unlocked" notification for every user who has access to the workspace and has the "workspace:unlocked" preference enabled.
7. THE Notification_Service SHALL store each notification with the following fields: id, userId, eventType, title, message, resourceType, resourceId, workspaceId, isRead, createdAt.

### Requirement 2: Real-Time Notification Delivery

**User Story:** As a platform user, I want to see new notifications appear instantly without refreshing the page, so that I can react to events in real time.

#### Acceptance Criteria

1. WHEN a new notification is created, THE Notification_Service SHALL publish the notification to the SSE_Channel associated with the target user.
2. THE SSE_Channel SHALL maintain a persistent connection per authenticated user for notification delivery.
3. IF the SSE connection drops, THEN THE Notification_Bell SHALL reconnect with exponential backoff up to 3 retries.
4. WHEN the SSE connection is not available, THE Notification_Dropdown SHALL fall back to polling the notifications API every 30 seconds.

### Requirement 3: Notification Bell and Badge

**User Story:** As a platform user, I want to see a count of unread notifications on the bell icon, so that I know at a glance whether there are new events.

#### Acceptance Criteria

1. THE Notification_Bell SHALL display a numeric badge showing the count of unread notifications for the current user.
2. WHEN the unread count is zero, THE Notification_Bell SHALL hide the badge.
3. WHEN the unread count exceeds 99, THE Notification_Bell SHALL display "99+".
4. WHEN a new notification arrives via SSE, THE Notification_Bell SHALL increment the badge count without a full page refresh.

### Requirement 4: Notification Dropdown

**User Story:** As a platform user, I want to view my recent notifications in a dropdown, so that I can quickly see what happened and navigate to the relevant resource.

#### Acceptance Criteria

1. WHEN the user clicks the Notification_Bell, THE Notification_Dropdown SHALL open and display the 20 most recent notifications sorted by createdAt descending.
2. THE Notification_Dropdown SHALL visually distinguish unread notifications from read notifications using a distinct background color or indicator dot.
3. WHEN the user clicks a notification, THE Notification_Dropdown SHALL navigate to the relevant resource (run detail page for run events, workspace detail page for workspace events).
4. WHEN the user clicks a notification, THE Notification_Service SHALL mark that notification as read.
5. THE Notification_Dropdown SHALL provide a "Mark all as read" button that marks all unread notifications as read for the current user.
6. WHEN the user clicks "Mark all as read", THE Notification_Service SHALL set isRead to true for all unread notifications belonging to that user.
7. THE Notification_Dropdown SHALL close when the user clicks outside of the dropdown area.

### Requirement 5: Webhook Registration

**User Story:** As an admin, I want to configure webhook URLs for specific workspaces or for the entire organization, so that external systems receive event notifications.

#### Acceptance Criteria

1. THE Webhook_Registration_API SHALL accept a webhook registration containing: url, secret, events list, scope (workspace or organization), and scopeId (workspaceId or organizationId).
2. WHEN a webhook registration request has an empty URL, THE Webhook_Registration_API SHALL return a 400 error with a descriptive message.
3. WHEN a webhook registration request has a URL that is not a valid HTTP or HTTPS URL, THE Webhook_Registration_API SHALL return a 400 error with a descriptive message.
4. WHEN a webhook registration request has an empty events list, THE Webhook_Registration_API SHALL return a 400 error with a descriptive message.
5. THE Webhook_Registration_API SHALL support the following event types: "run:started", "run:completed", "run:failed", "apply:started", "apply:completed", "apply:failed", "workspace:created", "workspace:deleted".
6. THE Webhook_Registration_API SHALL allow listing all webhook registrations filtered by scope and scopeId.
7. THE Webhook_Registration_API SHALL allow updating the url, secret, events list, and active status of an existing webhook registration.
8. THE Webhook_Registration_API SHALL allow deleting a webhook registration by id.
9. WHEN a webhook is registered with scope "organization", THE Webhook_Engine SHALL fire that webhook for events from all workspaces within that organization.

### Requirement 6: Webhook Payload and Signing

**User Story:** As an external system integrator, I want webhook payloads to contain structured event data and be cryptographically signed, so that I can verify authenticity and process events reliably.

#### Acceptance Criteria

1. THE Webhook_Engine SHALL send an HTTP POST request to the registered URL with a JSON payload containing: eventType, timestamp, webhookId, payload object with workspaceId, workspaceName, organizationId, organizationName, and event-specific data (runId, runStatus, environment for run events).
2. THE HMAC_Signer SHALL compute an HMAC-SHA256 signature over the raw JSON payload body using the webhook secret as the key.
3. THE Webhook_Engine SHALL include the signature in the "X-Signature-256" HTTP header of each delivery request.
4. THE Webhook_Engine SHALL include a "X-Webhook-Event" HTTP header containing the event type.
5. THE Webhook_Engine SHALL include a "X-Webhook-Delivery" HTTP header containing a unique delivery id.
6. FOR ALL webhook payloads, serializing the payload to JSON then computing HMAC-SHA256 with the secret then comparing to the X-Signature-256 header SHALL produce a match (round-trip signing property).

### Requirement 7: Webhook Retry Logic

**User Story:** As an admin, I want failed webhook deliveries to be retried automatically, so that transient failures do not cause missed events.

#### Acceptance Criteria

1. WHEN a webhook delivery receives an HTTP response with status code >= 400 or a network timeout, THE Webhook_Engine SHALL retry the delivery up to 3 times.
2. THE Webhook_Engine SHALL use exponential backoff intervals of 1 second, 5 seconds, and 30 seconds between retry attempts.
3. WHEN all 3 retry attempts fail, THE Webhook_Engine SHALL mark the delivery as "failed" in the Delivery_Log.
4. WHEN a retry attempt succeeds (HTTP 2xx response), THE Webhook_Engine SHALL mark the delivery as "delivered" and stop retrying.
5. THE Webhook_Engine SHALL record each delivery attempt in the WebhookDelivery table with: webhookId, eventId, attempt number, status, httpStatus, error message, and timestamp.

### Requirement 8: Webhook Delivery Log

**User Story:** As an admin, I want to view the history of webhook deliveries, so that I can troubleshoot integration issues.

#### Acceptance Criteria

1. THE Delivery_Log SHALL display webhook deliveries filtered by webhookId, sorted by createdAt descending.
2. THE Delivery_Log SHALL show for each delivery: event type, status (pending, delivered, failed), HTTP response code, attempt count, error message, and timestamp.
3. WHEN the user clicks a delivery entry, THE Delivery_Log SHALL show the full request payload that was sent.
4. THE Webhook_Registration_API SHALL expose a GET endpoint to list deliveries for a specific webhook with pagination support (page and pageSize query parameters).

### Requirement 9: Notification Preferences

**User Story:** As a platform user, I want to choose which event types generate in-app notifications for me, so that I only receive relevant alerts.

#### Acceptance Criteria

1. THE Notification_Preference_Service SHALL store per-user preferences as a map of event type to enabled/disabled boolean.
2. THE Notification_Preference_Service SHALL default all event types to enabled for new users.
3. WHEN a user updates notification preferences, THE Notification_Preference_Service SHALL persist the changes and apply them to all future notification creation.
4. THE Notification_Preference_Service SHALL expose GET and PUT endpoints for the current user's preferences.
5. THE Notification_Dropdown SHALL include a link to the notification preferences page.

### Requirement 10: Webhook Configuration UI

**User Story:** As an admin, I want a UI to manage webhook configurations, so that I can add, edit, and remove webhooks without using the API directly.

#### Acceptance Criteria

1. THE Settings page SHALL include a "Webhooks" section accessible to users with the "operator" or "admin" role.
2. THE Webhooks section SHALL display all webhook registrations for the current organization scope, showing URL, event types, active status, and creation date.
3. WHEN the user clicks "Add Webhook", THE Webhooks section SHALL open a form to enter URL, secret, event types (multi-select), and scope (workspace or organization).
4. WHEN the user clicks "Edit" on a webhook, THE Webhooks section SHALL open a pre-filled form allowing updates to URL, secret, events, and active status.
5. WHEN the user clicks "Delete" on a webhook, THE Webhooks section SHALL prompt for confirmation before deleting the webhook registration.
6. WHEN the user clicks "Deliveries" on a webhook, THE Webhooks section SHALL navigate to or open the Delivery_Log filtered to that webhook.
