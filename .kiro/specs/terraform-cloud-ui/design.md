# Design Document: Terraform Cloud UI

## Overview

This design describes a complete frontend rebuild of the Terraform Validation Platform's React SPA, replacing the current minimal dashboard/run-details view with a professional interface modeled after HCP Terraform Cloud. The new UI introduces a persistent dark sidebar, workspace-centric navigation, run timeline visualizations, structured plan diffs, and a comprehensive design token system.

The frontend is built with React 18 + TypeScript + Vite. It consumes the existing .NET backend REST API (`packages/frontend/src/api/client.ts`) and SSE endpoints — no backend changes are required. New dependencies include React Router v6 for client-side routing and TanStack Query (React Query) for server-state management.

### Key Design Decisions

1. **React Router v6** for declarative, URL-based routing with nested layouts — enables bookmarkable URLs, browser history, and breadcrumb generation from route matches.
2. **TanStack Query** for server-state caching, background refetching, and optimistic updates — avoids hand-rolled fetch/cache logic and pairs well with the existing `fetchApi` helper.
3. **React Context** for lightweight client-side state (auth, org selection, theme) — avoids Redux overhead for simple cross-cutting concerns.
4. **CSS Custom Properties (Design Tokens)** for theming — enables runtime theme switching and consistent styling without a CSS-in-JS runtime.
5. **EventSource (SSE)** with a custom `useSSE` hook for real-time run updates — reuses the existing `subscribeToRunEvents` API client function with added reconnection logic.

## Architecture

### Component Hierarchy

```mermaid
graph TD
    App[App - Router + Providers]
    App --> AppShell[AppShell]
    AppShell --> Sidebar[Sidebar]
    AppShell --> TopHeader[TopHeader]
    AppShell --> ContentArea[ContentArea - Outlet]

    Sidebar --> OrgSelector[OrganizationSelector]
    Sidebar --> NavLinks[NavLinks]
    TopHeader --> Breadcrumbs[Breadcrumbs]
    TopHeader --> NotificationBell[NotificationBell]
    TopHeader --> UserAvatar[UserAvatar]

    ContentArea --> WorkspaceListPage
    ContentArea --> WorkspaceDetailPage
    ContentArea --> RunDetailPage
    ContentArea --> PolicySetsPage
    ContentArea --> SettingsPage
    ContentArea --> NotFoundPage

    WorkspaceDetailPage --> TabBar[TabBar]
    TabBar --> OverviewTab
    TabBar --> RunsTab
    TabBar --> StateTab
    TabBar --> VariablesTab
    TabBar --> SettingsTab

    RunDetailPage --> RunTimeline
    RunDetailPage --> PlanDiffView
    RunDetailPage --> ResourceSummaryBar
    RunDetailPage --> PolicyCheckPanel
    RunDetailPage --> CostPanel
    RunDetailPage --> RunActions
```

### Data Flow

```mermaid
flowchart LR
    API[".NET Backend API"]
    SSE["SSE Endpoint"]
    TQ["TanStack Query Cache"]
    CTX["React Context (Auth, Org, Theme)"]
    UI["React Components"]

    API -->|REST| TQ
    SSE -->|EventSource| UI
    TQ -->|cached data| UI
    CTX -->|client state| UI
    UI -->|mutations| API
    UI -->|invalidate| TQ
```

## Components and Interfaces

### Route Structure

| Path | Component | Description |
|------|-----------|-------------|
| `/` | Redirect | Redirects to `/workspaces` |
| `/workspaces` | `WorkspaceListPage` | Filterable workspace list/grid |
| `/workspaces/:id` | `WorkspaceDetailPage` | Tabbed workspace detail (Overview, Runs, State, Variables, Settings) |
| `/workspaces/:id/runs/:runId` | `RunDetailPage` | Run timeline, plan diff, policy checks, cost, actions |
| `/policy-sets` | `PolicySetsPage` | Organization-level policy sets |
| `/settings` | `SettingsPage` | Organization-level settings |
| `*` | `NotFoundPage` | 404 with link back to `/workspaces` |

### Layout Components

#### AppShell

The root layout component rendered by React Router's `<Outlet>`. Manages sidebar collapse state and responsive behavior.

```typescript
interface AppShellProps {
  children?: React.ReactNode; // via Outlet
}
```

#### Sidebar

Persistent left navigation with dark background. Supports three modes: expanded (desktop), icon-only (tablet), hidden (mobile).

```typescript
interface SidebarProps {
  collapsed: boolean;
  onToggle: () => void;
  currentPath: string;
}
```

Navigation items: Workspaces, Runs, Policy Sets, Registry, Settings.

#### TopHeader

Horizontal bar above content area.

```typescript
interface TopHeaderProps {
  onMenuToggle: () => void; // mobile hamburger
  showMenuButton: boolean;  // true on mobile
}
```

#### Breadcrumbs

Auto-generated from React Router route matches. Each segment is a clickable link.

### Shared Components

#### StatusBadge

```typescript
type RunDisplayStatus =
  | 'Planning' | 'Planned' | 'Applying' | 'Applied'
  | 'Errored' | 'Discarded' | 'Cancelled'
  | 'Policy Checked' | 'Cost Estimated';

interface StatusBadgeProps {
  status: RunDisplayStatus;
  size?: 'sm' | 'md';
}
```

Color mapping (pure function):
- `Planning`, `Applying` → info blue `#36C5F0`
- `Planned`, `Policy Checked`, `Cost Estimated` → warning yellow `#ECB22E`
- `Applied` → success green `#2EB67D`
- `Errored` → error red `#E01E5A`
- `Discarded`, `Cancelled` → neutral gray `#6B7280`

#### RunTimeline

```typescript
type RunStage =
  | 'Triggered' | 'Planning' | 'Plan Finished' | 'Policy Check'
  | 'Cost Estimation' | 'Needs Confirmation' | 'Applying' | 'Applied';

interface RunTimelineProps {
  stages: RunStage[];
  currentStage: RunStage;
  errorStage?: RunStage;
  onStageClick?: (stage: RunStage) => void;
  orientation?: 'horizontal' | 'vertical'; // horizontal on desktop, vertical on mobile
}
```

#### PlanDiffView

```typescript
type ChangeType = 'create' | 'update' | 'destroy';

interface ResourceChange {
  address: string;
  resourceType: string;
  changeType: ChangeType;
  before?: Record<string, unknown>;
  after?: Record<string, unknown>;
}

interface PlanDiffViewProps {
  changes: ResourceChange[];
  expandedAddresses?: Set<string>;
  onToggleExpand: (address: string) => void;
}
```

#### ResourceSummaryBar

```typescript
interface ResourceSummaryBarProps {
  creates: number;
  updates: number;
  destroys: number;
}
```

#### WorkspaceCard

```typescript
interface WorkspaceCardProps {
  id: string;
  name: string;
  lastRunStatus?: RunDisplayStatus;
  resourceCount: number;
  terraformVersion: string;
  executionMode: string;
  lastUpdated: string;
  tags: string[];
  onClick: (id: string) => void;
}
```

### Page Components

#### WorkspaceListPage

Fetches workspaces via TanStack Query. Supports:
- Text search (filters by name, client-side)
- Tag filter dropdown
- Status filter dropdown
- View toggle (grid / list)
- "New Workspace" button

#### WorkspaceDetailPage

Uses React Router nested routes or a local tab state to render sub-views:
- **Overview**: Latest run summary, health indicators, metadata sidebar
- **Runs**: Run list with timeline layout, status/date filters, "Queue Plan" button
- **State**: Current state version, resource list, state history, version comparison
- **Variables**: Terraform/environment variable management with sensitive masking
- **Settings**: General, VCS, Notifications, Destruction, Team Access sections

#### RunDetailPage

Fetches run + report data. Renders:
- RunTimeline (stage progression)
- ResourceSummaryBar
- PlanDiffView (structured) or raw log toggle
- PolicyCheckPanel
- CostPanel
- Action buttons (Confirm & Apply, Discard, Cancel) based on run stage

### Context Providers

```typescript
// AuthContext
interface AuthContextValue {
  user: { id: string; name: string; avatarUrl?: string } | null;
  token: string | null;
  login: (token: string) => void;
  logout: () => void;
}

// OrganizationContext
interface OrganizationContextValue {
  selectedOrg: string;
  organizations: string[];
  setSelectedOrg: (org: string) => void;
}

// ThemeContext (extends existing ThemeProvider)
interface ThemeContextValue {
  dark: boolean;
  toggle: () => void;
}
```

### Custom Hooks

```typescript
// useSSE — manages EventSource lifecycle with reconnection
function useSSE(runId: string | null, onEvent: (event: RunStatusEvent) => void): {
  connected: boolean;
  error: boolean;
};

// useWorkspaces — TanStack Query wrapper
function useWorkspaces(orgId: string): UseQueryResult<Workspace[]>;

// useRuns — TanStack Query wrapper with filters
function useRuns(workspaceId: string, filters?: RunFilters): UseQueryResult<Run[]>;
```

## Data Models

### Frontend Type Extensions

The existing API client types (`Run`, `Report`, `PlanSummary`, etc.) are reused directly. Additional frontend-only types:

```typescript
// Workspace — maps environment groupings to the workspace concept
interface Workspace {
  id: string;
  name: string;
  description?: string;
  terraformVersion: string;
  executionMode: 'plan-only' | 'local-apply';
  vcsConnection?: {
    repository: string;
    branch: string;
    workingDirectory: string;
  };
  tags: string[];
  locked: boolean;
  lockingRunId?: string;
  resourceCount: number;
  lastRun?: Run;
  lastSuccessfulRunAt?: string;
  createdAt: string;
  updatedAt: string;
}

// Variable
interface Variable {
  id: string;
  key: string;
  value: string;
  description?: string;
  category: 'terraform' | 'environment';
  sensitive: boolean;
}

// PolicySet
interface PolicySet {
  id: string;
  name: string;
  enforcementLevel: 'advisory' | 'soft-mandatory' | 'hard-mandatory';
  workspaceCount: number;
  policies: Policy[];
}

interface Policy {
  id: string;
  name: string;
  description: string;
}

// StateVersion
interface StateVersion {
  version: number;
  serial: number;
  updatedAt: string;
  runId: string;
  resources: StateResource[];
}

interface StateResource {
  address: string;
  resourceType: string;
}

// Toast notification
interface ToastNotification {
  id: string;
  type: 'success' | 'error' | 'info' | 'warning';
  message: string;
  runId?: string;
  timestamp: number;
}
```

### Design Tokens (CSS Custom Properties)

Defined in `packages/frontend/src/styles/tokens.css`:

```css
:root {
  /* Colors — Sidebar */
  --color-sidebar-bg: #1A1C21;
  --color-sidebar-text: #F7F8FA;
  --color-sidebar-hover: #2A2D35;
  --color-sidebar-active: #3A3D45;

  /* Colors — Content */
  --color-content-bg: #FFFFFF;
  --color-surface: #F7F8FA;
  --color-border: #E2E4E9;

  /* Colors — Text */
  --color-text-primary: #1A1C21;
  --color-text-secondary: #6B7280;
  --color-text-tertiary: #9CA3AF;

  /* Colors — Semantic */
  --color-success: #2EB67D;
  --color-warning: #ECB22E;
  --color-error: #E01E5A;
  --color-info: #36C5F0;

  /* Colors — Status Badge Backgrounds (10% opacity tints) */
  --color-success-bg: rgba(46, 182, 125, 0.1);
  --color-warning-bg: rgba(236, 178, 46, 0.1);
  --color-error-bg: rgba(224, 30, 90, 0.1);
  --color-info-bg: rgba(54, 197, 240, 0.1);
  --color-neutral: #6B7280;
  --color-neutral-bg: rgba(107, 114, 128, 0.1);

  /* Typography */
  --font-family: 'Inter', system-ui, -apple-system, sans-serif;
  --font-size-xs: 0.75rem;   /* 12px */
  --font-size-sm: 0.8125rem; /* 13px */
  --font-size-md: 0.875rem;  /* 14px */
  --font-size-lg: 1rem;      /* 16px */
  --font-size-xl: 1.25rem;   /* 20px */
  --font-size-2xl: 1.5rem;   /* 24px */
  --font-mono: 'SF Mono', 'Fira Code', 'Cascadia Code', monospace;

  /* Spacing — 4px base unit */
  --space-1: 4px;
  --space-2: 8px;
  --space-3: 12px;
  --space-4: 16px;
  --space-5: 20px;
  --space-6: 24px;
  --space-8: 32px;
  --space-10: 40px;
  --space-12: 48px;

  /* Border Radius */
  --radius-sm: 4px;   /* inputs, badges */
  --radius-md: 6px;   /* cards, panels */
  --radius-lg: 8px;   /* modals */
  --radius-full: 9999px; /* pills */

  /* Shadows */
  --shadow-sm: 0 1px 2px rgba(0, 0, 0, 0.05);
  --shadow-md: 0 4px 6px rgba(0, 0, 0, 0.07);
  --shadow-lg: 0 10px 15px rgba(0, 0, 0, 0.1);

  /* Transitions */
  --transition-fast: 150ms ease;
  --transition-normal: 250ms ease;

  /* Layout */
  --sidebar-width: 240px;
  --sidebar-collapsed-width: 56px;
  --header-height: 56px;

  /* Breakpoints (used in media queries, not as custom properties) */
  /* Desktop: >= 1024px */
  /* Tablet: 768px - 1023px */
  /* Mobile: < 768px */
}
```

### Responsive Breakpoints

| Breakpoint | Width | Sidebar | Grid Columns |
|-----------|-------|---------|-------------|
| Desktop | ≥ 1024px | Full expanded (240px) | 3 |
| Tablet | 768–1023px | Icon-only (56px) | 2 |
| Mobile | < 768px | Hidden (hamburger) | 1 |

### SSE Integration Flow

```mermaid
sequenceDiagram
    participant UI as RunDetailPage
    participant Hook as useSSE Hook
    participant ES as EventSource
    participant API as Backend SSE

    UI->>Hook: useSSE(runId, onEvent)
    Hook->>ES: new EventSource(/api/v1/events/{runId})
    ES->>API: GET (SSE stream)
    loop While run is active
        API-->>ES: status update event
        ES-->>Hook: onmessage
        Hook-->>UI: onEvent(RunStatusEvent)
        UI->>UI: Update RunTimeline, StatusBadge
    end
    alt Run completes
        Hook->>ES: close()
        UI->>UI: Show Toast notification
    end
    alt Connection lost
        Hook->>Hook: Exponential backoff (max 3 retries)
        Hook->>ES: new EventSource (reconnect)
    end
```

### File Structure

```
packages/frontend/src/
├── api/
│   └── client.ts                    (existing — no changes)
├── components/
│   ├── layout/
│   │   ├── AppShell.tsx
│   │   ├── Sidebar.tsx
│   │   ├── TopHeader.tsx
│   │   └── Breadcrumbs.tsx
│   ├── common/
│   │   ├── Button.tsx
│   │   ├── Badge.tsx
│   │   ├── Card.tsx
│   │   ├── Table.tsx
│   │   ├── Tabs.tsx
│   │   ├── Modal.tsx
│   │   ├── Dropdown.tsx
│   │   ├── Tooltip.tsx
│   │   ├── SkeletonScreen.tsx
│   │   ├── Toast.tsx
│   │   └── EmptyState.tsx
│   ├── runs/
│   │   ├── RunTimeline.tsx
│   │   ├── PlanDiffView.tsx
│   │   ├── ResourceSummaryBar.tsx
│   │   ├── PolicyCheckPanel.tsx
│   │   ├── CostPanel.tsx
│   │   └── RunActions.tsx
│   └── workspace/
│       ├── WorkspaceCard.tsx
│       ├── WorkspaceGrid.tsx
│       └── EnvironmentBadge.tsx
├── contexts/
│   ├── AuthContext.tsx
│   ├── OrgContext.tsx
│   └── ThemeContext.tsx             (refactored from existing ThemeProvider)
├── hooks/
│   ├── useSSE.ts
│   ├── useRuns.ts
│   └── useWorkspaces.ts
├── pages/
│   ├── WorkspaceListPage.tsx
│   ├── WorkspaceDetailPage.tsx
│   ├── RunDetailPage.tsx
│   ├── PolicySetsPage.tsx
│   ├── SettingsPage.tsx
│   └── NotFoundPage.tsx
├── styles/
│   ├── tokens.css
│   └── global.css
├── types/
│   └── index.ts
└── main.tsx                         (rewritten with Router + providers)
```
