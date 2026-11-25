# Visual Infrastructure Designer — Technical Specification

> **Module:** `visual-infra-designer`
> **Version:** 1.0.0-draft
> **Last Updated:** 2026-07-02
> **Status:** Proposed
> **Owner:** Platform Engineering

---

## 1. Overview

### 1.1 Purpose

The Visual Infrastructure Designer is a drag-and-drop graphical editor that enables users to design AWS infrastructure architectures visually and generate production-ready Terraform HCL code. It bridges the gap between architectural planning and Infrastructure-as-Code implementation, reducing manual HCL authoring errors and accelerating infrastructure provisioning workflows.

### 1.2 Integration Context

This module integrates into the existing Terraform Cloud-like platform as a first-class feature:

- **Entry Points:**
  - Workspace detail page → "Design Infrastructure" action button
  - Standalone route `/designer` for org-wide design management
  - Workspace creation wizard → optional "Start from visual design" step
- **Platform Stack:**
  - Backend: .NET 10, Entity Framework Core, PostgreSQL, Redis, Clean Architecture (Domain / Application / Infrastructure / Api layers)
  - Frontend: React 18+ with TypeScript, Vite bundler, CSS Modules
  - Desktop: Tauri 2 (native file system access for export/import)
- **Relationship to Existing Modules:**
  - Workspace module: designs can be linked to workspaces for direct export
  - VCS module: exported .tf files can be committed to connected repositories
  - Run module: exported designs can trigger plan/apply workflows

### 1.3 Target Quality

- Production-grade, enterprise-level reliability
- Accessible (WCAG 2.1 AA compliance)
- Performance-optimized for complex architectures (100+ resources)
- Secure by design — no secrets in generated code

---

## 2. Core Features

### 2.1 Drag-and-Drop Canvas

| Capability | Description |
|---|---|
| Service palette | Left sidebar with categorized AWS service icons; supports drag initiation |
| Canvas drop zone | Accepts dropped services, creates resource nodes at drop position |
| Node repositioning | Free-form drag to reposition nodes on canvas |
| Edge drawing | Click-and-drag from node connection ports to create relationships |
| Multi-select | Shift+click or lasso selection for bulk operations |
| Group containers | VPC/Subnet nodes act as containers; child nodes inherit network context |
| Snap-to-grid | Optional grid alignment (configurable: 10px, 20px, 50px) |
| Minimap | Viewport navigator for large designs |
| Pan & Zoom | Mouse wheel zoom, middle-click pan, pinch-to-zoom on trackpad |

### 2.2 Properties Panel (Click-to-Configure)

- Dynamic form rendered based on `ResourceSchema` for the selected node's resource type
- Form fields map directly to Terraform resource arguments
- Field types: text, number, boolean toggle, select/dropdown, multi-select, key-value map, CIDR input, JSON editor
- Inline validation with error messages (required fields, format validation, CIDR notation, ARN format)
- Contextual help tooltips linking to AWS/Terraform documentation
- Reference fields auto-populate with available resources from the canvas (e.g., VPC dropdown shows all VPC nodes)

### 2.3 Real-Time Terraform Code Generation

- Live HCL preview updates as nodes/edges/properties are modified
- Syntax-highlighted code display (HCL grammar)
- Per-resource view or full-file view toggle
- Copy-to-clipboard support
- Generated code follows HashiCorp style conventions (`terraform fmt` compliant)
- Debounced generation (300ms after last change) to avoid excessive recomputation

### 2.4 Save/Load Designs

- Designs persist to PostgreSQL via the API
- Auto-save every 30 seconds (configurable, debounced — skips if no changes)
- Manual save via Ctrl+S or toolbar button
- Design list view with search, sort, and filter (by workspace, creator, date)
- Design thumbnails generated on save (canvas snapshot as PNG, stored in object storage)
- Version history: each save creates a snapshot; users can browse and restore previous versions

### 2.5 Export to Workspace / Directory

- Export generates `.tf` files organized by concern:
  - `main.tf` — primary resource definitions
  - `variables.tf` — extracted input variables
  - `outputs.tf` — exported resource attributes
  - `providers.tf` — AWS provider configuration
  - `terraform.tf` — required_providers and backend config
- Export targets:
  - Local filesystem directory (Tauri native file dialog)
  - Linked workspace directory (platform-managed)
  - VCS repository (commit to branch via platform VCS integration)
- Export options:
  - Overwrite existing / merge with existing
  - Include README.md with architecture diagram reference
  - Select Terraform version compatibility (1.5+, 1.6+, 1.7+)

### 2.6 Import Existing .tf Files (Phase 2)

- Parse HCL files and reconstruct visual diagram
- Maintain resource relationships via reference analysis
- Handle unknown resource types gracefully (generic node with raw config)
- Support partial import (select which resources to visualize)

### 2.7 AI Agent Assistance (Phase 3)

- Natural language → architecture generation ("Create a 3-tier web app with RDS and Redis")
- Auto-configuration suggestions based on best practices
- Security posture recommendations (e.g., "This S3 bucket is public — add bucket policy")
- Cost estimation annotations on nodes



---

## 3. Supported AWS Services (Phase 1)

Phase 1 targets 25+ services across 7 categories, covering the most common architectural patterns.

### 3.1 Compute

| Service | Terraform Resource | Key Properties |
|---|---|---|
| EC2 Instance | `aws_instance` | ami, instance_type, subnet_id, security_groups, key_name, user_data |
| Lambda Function | `aws_lambda_function` | function_name, runtime, handler, memory_size, timeout, environment |
| ECS Cluster | `aws_ecs_cluster` | name, capacity_providers, setting |
| ECS Service | `aws_ecs_service` | cluster, task_definition, desired_count, launch_type, network_configuration |
| ECS Task Definition | `aws_ecs_task_definition` | family, cpu, memory, container_definitions, network_mode |
| EKS Cluster | `aws_eks_cluster` | name, role_arn, vpc_config, version |
| Auto Scaling Group | `aws_autoscaling_group` | min_size, max_size, desired_capacity, launch_template, vpc_zone_identifier |
| Launch Template | `aws_launch_template` | image_id, instance_type, network_interfaces, user_data |

### 3.2 Storage

| Service | Terraform Resource | Key Properties |
|---|---|---|
| S3 Bucket | `aws_s3_bucket` | bucket, acl, versioning, server_side_encryption_configuration |
| S3 Bucket Policy | `aws_s3_bucket_policy` | bucket, policy |
| EBS Volume | `aws_ebs_volume` | availability_zone, size, type, encrypted, kms_key_id |
| EFS File System | `aws_efs_file_system` | creation_token, encrypted, performance_mode, throughput_mode |
| EFS Mount Target | `aws_efs_mount_target` | file_system_id, subnet_id, security_groups |

### 3.3 Database

| Service | Terraform Resource | Key Properties |
|---|---|---|
| RDS Instance | `aws_db_instance` | engine, engine_version, instance_class, allocated_storage, db_name, username, password |
| RDS Aurora Cluster | `aws_rds_cluster` | engine, engine_version, master_username, master_password, database_name |
| DynamoDB Table | `aws_dynamodb_table` | name, billing_mode, hash_key, range_key, attribute, global_secondary_index |
| ElastiCache Cluster | `aws_elasticache_cluster` | cluster_id, engine, node_type, num_cache_nodes, parameter_group_name |
| ElastiCache Replication Group | `aws_elasticache_replication_group` | description, node_type, num_cache_clusters, automatic_failover_enabled |

### 3.4 Networking

| Service | Terraform Resource | Key Properties |
|---|---|---|
| VPC | `aws_vpc` | cidr_block, enable_dns_support, enable_dns_hostnames, tags |
| Subnet | `aws_subnet` | vpc_id, cidr_block, availability_zone, map_public_ip_on_launch |
| Security Group | `aws_security_group` | name, description, vpc_id, ingress, egress |
| Internet Gateway | `aws_internet_gateway` | vpc_id, tags |
| NAT Gateway | `aws_nat_gateway` | allocation_id, subnet_id, connectivity_type |
| Elastic IP | `aws_eip` | domain, instance, network_interface |
| Route Table | `aws_route_table` | vpc_id, route |
| Route Table Association | `aws_route_table_association` | subnet_id, route_table_id |
| ALB | `aws_lb` | name, internal, load_balancer_type("application"), subnets, security_groups |
| NLB | `aws_lb` | name, internal, load_balancer_type("network"), subnets |
| ALB Target Group | `aws_lb_target_group` | name, port, protocol, vpc_id, health_check |
| ALB Listener | `aws_lb_listener` | load_balancer_arn, port, protocol, default_action |
| CloudFront Distribution | `aws_cloudfront_distribution` | origin, default_cache_behavior, viewer_certificate, enabled |

### 3.5 IAM

| Service | Terraform Resource | Key Properties |
|---|---|---|
| IAM Role | `aws_iam_role` | name, assume_role_policy, managed_policy_arns |
| IAM Policy | `aws_iam_policy` | name, description, policy (JSON document) |
| IAM Role Policy Attachment | `aws_iam_role_policy_attachment` | role, policy_arn |
| IAM Instance Profile | `aws_iam_instance_profile` | name, role |

### 3.6 Messaging & Events

| Service | Terraform Resource | Key Properties |
|---|---|---|
| SQS Queue | `aws_sqs_queue` | name, delay_seconds, max_message_size, visibility_timeout_seconds, fifo_queue |
| SNS Topic | `aws_sns_topic` | name, display_name, fifo_topic |
| SNS Subscription | `aws_sns_topic_subscription` | topic_arn, protocol, endpoint |
| EventBridge Rule | `aws_cloudwatch_event_rule` | name, schedule_expression, event_pattern |
| EventBridge Target | `aws_cloudwatch_event_target` | rule, target_id, arn |

### 3.7 Monitoring & Observability

| Service | Terraform Resource | Key Properties |
|---|---|---|
| CloudWatch Log Group | `aws_cloudwatch_log_group` | name, retention_in_days, kms_key_id |
| CloudWatch Metric Alarm | `aws_cloudwatch_metric_alarm` | alarm_name, comparison_operator, evaluation_periods, metric_name, namespace, period, statistic, threshold |
| CloudWatch Dashboard | `aws_cloudwatch_dashboard` | dashboard_name, dashboard_body |



---

## 4. Data Model

### 4.1 Entity Relationship Diagram (Conceptual)

```
Organization 1──* InfraDesign 1──* DesignNode
                                  1──* DesignEdge
                                  1──* DesignVersion

DesignEdge ──> SourceNode (DesignNode)
DesignEdge ──> TargetNode (DesignNode)

ResourceSchema (static catalog, no FK to designs)
```

### 4.2 InfraDesign

The root entity representing a single infrastructure design/diagram.

```csharp
public class InfraDesign : BaseAuditableEntity
{
    public Guid Id { get; set; }
    public string Name { get; set; }                    // max 200 chars
    public Guid OrganizationId { get; set; }
    public Guid? WorkspaceId { get; set; }              // nullable — standalone designs
    public Guid CreatedBy { get; set; }                 // UserId
    public string? Description { get; set; }            // max 2000 chars
    public string CanvasJson { get; set; }              // React Flow viewport state (zoom, pan)
    public string? ThumbnailUrl { get; set; }           // S3/blob URL for design preview
    public DesignStatus Status { get; set; }            // Draft, Valid, Invalid, Archived
    public string? LastGeneratedHash { get; set; }      // SHA256 of last generated .tf content
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public ICollection<DesignNode> Nodes { get; set; }
    public ICollection<DesignEdge> Edges { get; set; }
    public ICollection<DesignVersion> Versions { get; set; }
    public Organization Organization { get; set; }
    public Workspace? Workspace { get; set; }
}

public enum DesignStatus
{
    Draft,
    Valid,
    Invalid,
    Archived
}
```

**Database Indexes:**
- `IX_InfraDesign_OrganizationId` (for org-scoped listing)
- `IX_InfraDesign_WorkspaceId` (for workspace association lookup)
- `IX_InfraDesign_CreatedBy` (for user's designs)
- `IX_InfraDesign_Status` (for filtering)

### 4.3 DesignNode

Represents a single AWS resource on the canvas.

```csharp
public class DesignNode : BaseEntity
{
    public Guid Id { get; set; }
    public Guid DesignId { get; set; }
    public string ResourceType { get; set; }            // e.g., "aws_instance", "aws_vpc"
    public string Label { get; set; }                   // User-friendly display name
    public double PositionX { get; set; }               // Canvas X coordinate
    public double PositionY { get; set; }               // Canvas Y coordinate
    public double? Width { get; set; }                  // For container nodes (VPC, Subnet)
    public double? Height { get; set; }                 // For container nodes
    public Guid? ParentNodeId { get; set; }             // Container parent (e.g., Subnet → VPC)
    public string ConfigJson { get; set; }              // Resource configuration (Terraform args as JSON)
    public string TerraformResourceName { get; set; }   // e.g., "main_vpc", "web_server"
    public bool IsValid { get; set; }                   // Passes schema validation
    public string? ValidationErrors { get; set; }       // JSON array of validation error messages
    public int ZIndex { get; set; }                     // Rendering order

    // Navigation
    public InfraDesign Design { get; set; }
    public DesignNode? ParentNode { get; set; }
    public ICollection<DesignNode> ChildNodes { get; set; }
}
```

**Database Indexes:**
- `IX_DesignNode_DesignId` (for loading all nodes of a design)
- `IX_DesignNode_ParentNodeId` (for container hierarchy queries)
- Unique constraint: `UQ_DesignNode_DesignId_TerraformResourceName`

### 4.4 DesignEdge

Represents a connection/relationship between two resources.

```csharp
public class DesignEdge : BaseEntity
{
    public Guid Id { get; set; }
    public Guid DesignId { get; set; }
    public Guid SourceNodeId { get; set; }
    public Guid TargetNodeId { get; set; }
    public EdgeType EdgeType { get; set; }
    public string? Label { get; set; }                  // Optional display label
    public string? SourceHandle { get; set; }           // Connection port identifier on source
    public string? TargetHandle { get; set; }           // Connection port identifier on target
    public string? ConfigJson { get; set; }             // Edge-specific config (e.g., port number for SG rules)

    // Navigation
    public InfraDesign Design { get; set; }
    public DesignNode SourceNode { get; set; }
    public DesignNode TargetNode { get; set; }
}

public enum EdgeType
{
    Reference,      // Generic terraform reference (resource.id)
    Network,        // Network connectivity (subnet, route, SG rule)
    Iam,            // IAM relationship (role attachment, policy)
    DataFlow,       // Data movement (S3 → Lambda trigger, SQS → consumer)
    DnsRouting      // DNS/routing (CloudFront → ALB, Route53 → resource)
}
```

**Database Indexes:**
- `IX_DesignEdge_DesignId` (for loading all edges of a design)
- `IX_DesignEdge_SourceNodeId` (for outgoing connections)
- `IX_DesignEdge_TargetNodeId` (for incoming connections)

### 4.5 DesignVersion

Snapshot of a design at a point in time for version history.

```csharp
public class DesignVersion : BaseEntity
{
    public Guid Id { get; set; }
    public Guid DesignId { get; set; }
    public int VersionNumber { get; set; }              // Auto-increment per design
    public string SnapshotJson { get; set; }            // Full serialized state (nodes + edges + canvas)
    public string? ChangeDescription { get; set; }      // Optional commit message
    public Guid CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }

    // Navigation
    public InfraDesign Design { get; set; }
}
```

### 4.6 ResourceSchema (Static Catalog)

Defines the property schema for each supported AWS resource type. Stored as static JSON files in the application, cached in Redis.

```typescript
// Frontend TypeScript interface
interface ResourceSchema {
  resourceType: string;              // "aws_instance"
  displayName: string;               // "EC2 Instance"
  category: ServiceCategory;         // "compute"
  icon: string;                      // Icon component reference
  description: string;
  documentationUrl: string;          // Link to Terraform docs
  isContainer: boolean;              // Can contain child nodes (VPC, Subnet)
  connectionPorts: ConnectionPort[]; // Available connection points
  properties: PropertyDefinition[];
  requiredProperties: string[];
  outputs: OutputDefinition[];       // Attributes available for references
}

interface PropertyDefinition {
  name: string;                      // Terraform argument name
  displayName: string;
  type: 'string' | 'number' | 'boolean' | 'select' | 'multiselect' | 'map' | 'list' | 'cidr' | 'json' | 'reference';
  description: string;
  default?: any;
  required: boolean;
  sensitive: boolean;                // If true, extract to variable
  validation?: ValidationRule;
  options?: SelectOption[];          // For select/multiselect types
  referenceType?: string;            // For reference type — which resource type to reference
  group?: string;                    // Property group for UI organization
  advanced?: boolean;                // Show in "Advanced" section
  extractAsVariable?: boolean;       // Suggest extraction to variables.tf
}

interface ValidationRule {
  pattern?: string;                  // Regex pattern
  min?: number;
  max?: number;
  minLength?: number;
  maxLength?: number;
  cidr?: boolean;
  arn?: boolean;
  enum?: string[];
  customMessage?: string;
}

interface ConnectionPort {
  id: string;
  position: 'top' | 'bottom' | 'left' | 'right';
  type: 'source' | 'target' | 'both';
  allowedEdgeTypes: EdgeType[];
  allowedTargetTypes?: string[];     // Which resource types can connect here
  maxConnections?: number;
}

interface OutputDefinition {
  name: string;                      // e.g., "id", "arn", "public_ip"
  displayName: string;
  description: string;
  referenceExpression: string;       // e.g., "aws_instance.{name}.id"
}
```



---

## 5. API Endpoints

All endpoints are under the `/api/v1/designer` prefix and require authentication via the platform's existing JWT/cookie-based auth.

### 5.1 Design CRUD

#### POST /api/v1/designer/designs

Create a new infrastructure design.

**Authorization:** OperatorOrAdmin
**Request Body:**
```json
{
  "name": "Production Web Architecture",
  "description": "3-tier web application with ALB, ECS, and RDS",
  "workspaceId": "uuid-or-null",
  "nodes": [],
  "edges": []
}
```
**Response:** `201 Created`
```json
{
  "id": "guid",
  "name": "Production Web Architecture",
  "description": "...",
  "organizationId": "guid",
  "workspaceId": "guid-or-null",
  "status": "Draft",
  "createdAt": "2026-07-02T14:00:00Z",
  "updatedAt": "2026-07-02T14:00:00Z"
}
```

#### GET /api/v1/designer/designs

List all designs for the current organization.

**Authorization:** ViewerOrAbove
**Query Parameters:**
| Parameter | Type | Description |
|---|---|---|
| `workspaceId` | Guid? | Filter by workspace |
| `status` | string? | Filter by status (Draft, Valid, Invalid, Archived) |
| `search` | string? | Search by name/description |
| `sortBy` | string? | Sort field (name, createdAt, updatedAt). Default: updatedAt |
| `sortDir` | string? | asc or desc. Default: desc |
| `page` | int | Page number (1-based). Default: 1 |
| `pageSize` | int | Items per page (max 50). Default: 20 |

**Response:** `200 OK` — Paginated list with metadata
```json
{
  "items": [
    {
      "id": "guid",
      "name": "Production Web Architecture",
      "description": "...",
      "status": "Valid",
      "thumbnailUrl": "https://...",
      "nodeCount": 12,
      "createdBy": { "id": "guid", "name": "Jane Doe" },
      "updatedAt": "2026-07-02T14:00:00Z"
    }
  ],
  "totalCount": 42,
  "page": 1,
  "pageSize": 20,
  "totalPages": 3
}
```

#### GET /api/v1/designer/designs/{id}

Get a single design with all nodes and edges.

**Authorization:** ViewerOrAbove
**Response:** `200 OK`
```json
{
  "id": "guid",
  "name": "Production Web Architecture",
  "description": "...",
  "organizationId": "guid",
  "workspaceId": "guid-or-null",
  "status": "Valid",
  "canvasState": {
    "viewport": { "x": 0, "y": 0, "zoom": 1.0 }
  },
  "nodes": [
    {
      "id": "guid",
      "resourceType": "aws_vpc",
      "label": "Main VPC",
      "positionX": 100.0,
      "positionY": 50.0,
      "width": 800.0,
      "height": 600.0,
      "parentNodeId": null,
      "config": { "cidr_block": "10.0.0.0/16", "enable_dns_hostnames": true },
      "terraformResourceName": "main",
      "isValid": true,
      "validationErrors": null
    }
  ],
  "edges": [
    {
      "id": "guid",
      "sourceNodeId": "guid",
      "targetNodeId": "guid",
      "edgeType": "Network",
      "label": null,
      "config": null
    }
  ],
  "createdAt": "2026-07-02T14:00:00Z",
  "updatedAt": "2026-07-02T14:30:00Z"
}
```

#### PUT /api/v1/designer/designs/{id}

Full canvas save — replaces all nodes and edges.

**Authorization:** OperatorOrAdmin
**Request Body:** Same structure as GET response (nodes + edges + canvasState)
**Response:** `200 OK` — Updated design
**Concurrency:** Uses optimistic concurrency via `UpdatedAt` timestamp. Returns `409 Conflict` if the design was modified by another user since last load.

#### DELETE /api/v1/designer/designs/{id}

Soft-delete a design (sets status to Archived).

**Authorization:** OperatorOrAdmin
**Response:** `204 No Content`

### 5.2 Code Generation & Export

#### POST /api/v1/designer/designs/{id}/generate

Generate Terraform HCL files from the current design state.

**Authorization:** ViewerOrAbove
**Request Body:**
```json
{
  "terraformVersion": "1.7",
  "includeComments": true,
  "separateFiles": true,
  "backendConfig": {
    "type": "s3",
    "bucket": "my-tf-state",
    "key": "prod/terraform.tfstate",
    "region": "us-east-1"
  }
}
```
**Response:** `200 OK`
```json
{
  "files": [
    { "filename": "main.tf", "content": "resource \"aws_vpc\" \"main\" {\n  ...\n}" },
    { "filename": "variables.tf", "content": "variable \"region\" {\n  ...\n}" },
    { "filename": "outputs.tf", "content": "output \"vpc_id\" {\n  ...\n}" },
    { "filename": "providers.tf", "content": "provider \"aws\" {\n  ...\n}" },
    { "filename": "terraform.tf", "content": "terraform {\n  ...\n}" }
  ],
  "validationWarnings": [
    "aws_db_instance.primary: password is set directly — consider using a secret manager"
  ]
}
```

#### POST /api/v1/designer/designs/{id}/export

Export generated .tf files to a target location.

**Authorization:** OperatorOrAdmin
**Request Body:**
```json
{
  "target": "workspace",
  "workspaceId": "guid",
  "path": "infrastructure/",
  "overwrite": false,
  "createPullRequest": true,
  "commitMessage": "feat: initial infrastructure from visual designer",
  "terraformVersion": "1.7"
}
```
**Response:** `202 Accepted` — Export is async for VCS targets
```json
{
  "exportId": "guid",
  "status": "InProgress",
  "target": "workspace",
  "estimatedFiles": 5
}
```

#### POST /api/v1/designer/designs/{id}/validate

Validate the design for completeness and correctness.

**Authorization:** ViewerOrAbove
**Response:** `200 OK`
```json
{
  "isValid": false,
  "errors": [
    {
      "nodeId": "guid",
      "field": "subnet_id",
      "message": "Required field 'subnet_id' is not configured",
      "severity": "Error"
    }
  ],
  "warnings": [
    {
      "nodeId": "guid",
      "field": null,
      "message": "EC2 instance has no associated security group",
      "severity": "Warning"
    }
  ],
  "info": [
    {
      "nodeId": null,
      "field": null,
      "message": "Consider adding CloudWatch alarms for production workloads",
      "severity": "Info"
    }
  ]
}
```

### 5.3 Resource Schemas

#### GET /api/v1/designer/schemas

Get all available resource schemas (for populating the service palette).

**Authorization:** ViewerOrAbove
**Response:** `200 OK` — Array of schema summaries (without full property definitions)
**Caching:** Response cached in Redis (1 hour TTL), `Cache-Control: public, max-age=3600`

#### GET /api/v1/designer/schemas/{resourceType}

Get the full schema for a specific resource type.

**Authorization:** ViewerOrAbove
**Path Parameter:** `resourceType` — e.g., `aws_instance`, `aws_vpc`
**Response:** `200 OK` — Full `ResourceSchema` object
**Caching:** Same as above



---

## 6. Frontend Architecture

### 6.1 Component Hierarchy

```
InfraDesignerPage
├── DesignerToolbar
│   ├── SaveButton (with auto-save indicator)
│   ├── ExportButton → ExportDialog
│   ├── ValidateButton
│   ├── UndoRedoButtons
│   ├── ZoomControls (zoom in, out, fit, percentage display)
│   ├── LayoutButton → auto-arrange options (dagre, elk)
│   └── DesignNameEditor (inline editable title)
├── DesignerLayout (resizable 3-panel layout)
│   ├── ServicePalette (left sidebar, collapsible)
│   │   ├── PaletteSearch
│   │   ├── PaletteCategoryGroup (one per category)
│   │   │   └── PaletteItem (draggable service icon + label)
│   │   └── RecentlyUsedSection
│   ├── DesignerCanvas (center, flex-grow)
│   │   ├── ReactFlowProvider
│   │   │   ├── CustomNodes (per resource type category)
│   │   │   │   ├── ComputeNode
│   │   │   │   ├── StorageNode
│   │   │   │   ├── DatabaseNode
│   │   │   │   ├── NetworkContainerNode (VPC, Subnet — resizable)
│   │   │   │   ├── NetworkNode
│   │   │   │   ├── IamNode
│   │   │   │   ├── MessagingNode
│   │   │   │   └── MonitoringNode
│   │   │   ├── CustomEdges
│   │   │   │   ├── ReferenceEdge (solid line)
│   │   │   │   ├── NetworkEdge (dashed blue)
│   │   │   │   ├── IamEdge (dashed orange)
│   │   │   │   └── DataFlowEdge (animated dots)
│   │   │   └── MiniMap
│   │   └── CanvasDropZone (drag-over styling)
│   └── PropertiesPanel (right sidebar, collapsible)
│       ├── NodeHeader (icon, label, resource type, delete button)
│       ├── PropertyForm (dynamic based on schema)
│       │   ├── TextProperty
│       │   ├── NumberProperty
│       │   ├── BooleanProperty
│       │   ├── SelectProperty
│       │   ├── CidrProperty (with validation indicator)
│       │   ├── MapProperty (key-value editor)
│       │   ├── ListProperty (add/remove items)
│       │   ├── JsonProperty (Monaco editor)
│       │   └── ReferenceProperty (dropdown of available resources)
│       ├── ValidationSummary (errors for selected node)
│       └── NodeConnections (list of edges to/from this node)
└── CodePreviewPanel (bottom, collapsible, resizable height)
    ├── CodePreviewTabs (main.tf, variables.tf, outputs.tf, etc.)
    ├── CodeEditor (read-only Monaco with HCL syntax)
    └── CopyButton
```

### 6.2 State Management

**Primary State Store:** Zustand (lightweight, TypeScript-first)

```typescript
interface DesignerStore {
  // Design metadata
  design: InfraDesign | null;
  isDirty: boolean;
  isSaving: boolean;
  lastSavedAt: Date | null;

  // Canvas state
  nodes: DesignerNode[];
  edges: DesignerEdge[];
  viewport: Viewport;

  // Selection
  selectedNodeIds: string[];
  selectedEdgeIds: string[];

  // UI state
  isPaletteOpen: boolean;
  isPropertiesOpen: boolean;
  isCodePreviewOpen: boolean;
  activeCodeTab: string;

  // Schemas (cached)
  schemas: Map<string, ResourceSchema>;

  // Undo/Redo
  undoStack: DesignerSnapshot[];
  redoStack: DesignerSnapshot[];
  maxUndoLevels: 50;

  // Actions
  addNode: (type: string, position: XYPosition) => void;
  removeNodes: (ids: string[]) => void;
  updateNodeConfig: (id: string, config: Record<string, any>) => void;
  updateNodePosition: (id: string, position: XYPosition) => void;
  addEdge: (edge: NewEdge) => void;
  removeEdges: (ids: string[]) => void;
  undo: () => void;
  redo: () => void;
  save: () => Promise<void>;
  validate: () => Promise<ValidationResult>;
  generateCode: () => Promise<GeneratedFiles>;
}
```

**React Flow Integration:**
- Custom node types registered via `nodeTypes` prop
- Custom edge types registered via `edgeTypes` prop
- `onNodesChange` / `onEdgesChange` sync to Zustand store
- `onConnect` validates edge compatibility before adding
- `onDrop` handles palette → canvas drops

### 6.3 Key Libraries

| Library | Purpose | Version |
|---|---|---|
| `@xyflow/react` | Canvas / node graph editor | ^12.x |
| `zustand` | State management | ^5.x |
| `@monaco-editor/react` | HCL code preview | ^4.x |
| `react-hook-form` | Properties panel forms | ^7.x |
| `zod` | Form validation schemas | ^3.x |
| `@dnd-kit/core` | Palette drag-and-drop | ^6.x |
| `elkjs` | Auto-layout algorithm | ^0.9.x |
| `react-resizable-panels` | Resizable panel layout | ^2.x |
| `react-hotkeys-hook` | Keyboard shortcuts | ^4.x |
| `sonner` | Toast notifications | ^1.x |

### 6.4 Custom Node Component Structure

```tsx
// Example: ComputeNode.tsx
interface ComputeNodeProps {
  id: string;
  data: {
    label: string;
    resourceType: string;
    config: Record<string, any>;
    isValid: boolean;
    isSelected: boolean;
  };
}

const ComputeNode: React.FC<NodeProps<ComputeNodeProps>> = ({ id, data }) => {
  return (
    <div
      className={styles.computeNode}
      data-valid={data.isValid}
      data-selected={data.isSelected}
      role="button"
      aria-label={`${data.label} - ${data.resourceType}`}
      tabIndex={0}
    >
      <Handle type="target" position={Position.Top} id="in" />
      <div className={styles.nodeIcon}>
        <AwsIcon service={data.resourceType} size={32} />
      </div>
      <div className={styles.nodeLabel}>{data.label}</div>
      <div className={styles.nodeType}>{data.resourceType}</div>
      {!data.isValid && <ValidationBadge nodeId={id} />}
      <Handle type="source" position={Position.Bottom} id="out" />
      <Handle type="source" position={Position.Right} id="right" />
      <Handle type="target" position={Position.Left} id="left" />
    </div>
  );
};
```

### 6.5 File Structure

```
src/features/infra-designer/
├── InfraDesignerPage.tsx
├── InfraDesignerPage.module.css
├── components/
│   ├── canvas/
│   │   ├── DesignerCanvas.tsx
│   │   ├── DesignerCanvas.module.css
│   │   ├── nodes/
│   │   │   ├── ComputeNode.tsx
│   │   │   ├── StorageNode.tsx
│   │   │   ├── DatabaseNode.tsx
│   │   │   ├── NetworkContainerNode.tsx
│   │   │   ├── NetworkNode.tsx
│   │   │   ├── IamNode.tsx
│   │   │   ├── MessagingNode.tsx
│   │   │   ├── MonitoringNode.tsx
│   │   │   └── index.ts (nodeTypes registry)
│   │   ├── edges/
│   │   │   ├── ReferenceEdge.tsx
│   │   │   ├── NetworkEdge.tsx
│   │   │   ├── IamEdge.tsx
│   │   │   ├── DataFlowEdge.tsx
│   │   │   └── index.ts (edgeTypes registry)
│   │   └── CanvasDropZone.tsx
│   ├── palette/
│   │   ├── ServicePalette.tsx
│   │   ├── ServicePalette.module.css
│   │   ├── PaletteItem.tsx
│   │   └── PaletteCategoryGroup.tsx
│   ├── properties/
│   │   ├── PropertiesPanel.tsx
│   │   ├── PropertiesPanel.module.css
│   │   ├── PropertyForm.tsx
│   │   └── fields/
│   │       ├── TextProperty.tsx
│   │       ├── NumberProperty.tsx
│   │       ├── BooleanProperty.tsx
│   │       ├── SelectProperty.tsx
│   │       ├── CidrProperty.tsx
│   │       ├── MapProperty.tsx
│   │       ├── ListProperty.tsx
│   │       ├── JsonProperty.tsx
│   │       └── ReferenceProperty.tsx
│   ├── code-preview/
│   │   ├── CodePreviewPanel.tsx
│   │   └── CodePreviewPanel.module.css
│   └── toolbar/
│       ├── DesignerToolbar.tsx
│       └── DesignerToolbar.module.css
├── hooks/
│   ├── useDesignerStore.ts
│   ├── useAutoSave.ts
│   ├── useUndoRedo.ts
│   ├── useKeyboardShortcuts.ts
│   ├── useCodeGeneration.ts
│   ├── useDesignValidation.ts
│   └── usePaletteDragDrop.ts
├── services/
│   ├── designerApi.ts (API client functions)
│   ├── hclGenerator.ts (client-side HCL preview)
│   └── schemaService.ts (schema loading + caching)
├── schemas/
│   ├── aws-compute.json
│   ├── aws-storage.json
│   ├── aws-database.json
│   ├── aws-networking.json
│   ├── aws-iam.json
│   ├── aws-messaging.json
│   └── aws-monitoring.json
├── types/
│   ├── designer.types.ts
│   ├── schema.types.ts
│   └── api.types.ts
└── utils/
    ├── nodeFactory.ts (create new node with defaults)
    ├── edgeValidator.ts (validate edge connections)
    ├── layoutEngine.ts (auto-arrange algorithms)
    ├── terraformNaming.ts (generate valid TF resource names)
    └── canvasHelpers.ts
```



---

## 7. HCL Generation Rules

### 7.1 Core Principles

1. **Every node becomes a `resource` block** — The node's `resourceType` maps to the Terraform resource type, and `terraformResourceName` becomes the local name.
2. **Generated code must be `terraform fmt` compliant** — Proper indentation, spacing, and HCL syntax.
3. **Generated code must be `terraform validate` clean** — No missing required arguments, no invalid references.
4. **Secrets are never inlined** — Sensitive values (passwords, keys) are always extracted to variables with `sensitive = true`.

### 7.2 Resource Block Generation

```hcl
# Each node generates:
resource "<resource_type>" "<terraform_resource_name>" {
  # Properties from ConfigJson, mapped to HCL arguments
  <argument_name> = <value>

  # References from edges
  <reference_arg> = <source_resource_type>.<source_name>.<attribute>

  # Tags (auto-added if not explicitly configured)
  tags = {
    Name        = "<label>"
    ManagedBy   = "terraform"
    DesignedWith = "visual-infra-designer"
  }
}
```

### 7.3 Edge-to-Reference Mapping

Edges generate Terraform references based on edge type and connected resource types:

| Source Type | Target Type | Edge Type | Generated Reference |
|---|---|---|---|
| `aws_subnet` | `aws_vpc` | Network | `vpc_id = aws_vpc.<name>.id` |
| `aws_instance` | `aws_subnet` | Network | `subnet_id = aws_subnet.<name>.id` |
| `aws_instance` | `aws_security_group` | Network | `vpc_security_group_ids = [aws_security_group.<name>.id]` |
| `aws_instance` | `aws_iam_instance_profile` | IAM | `iam_instance_profile = aws_iam_instance_profile.<name>.name` |
| `aws_db_instance` | `aws_subnet` | Network | `db_subnet_group_name = aws_db_subnet_group.<name>.name` |
| `aws_lambda_function` | `aws_iam_role` | IAM | `role = aws_iam_role.<name>.arn` |
| `aws_ecs_service` | `aws_lb_target_group` | Reference | generates `aws_lb_target_group_attachment` |
| `aws_nat_gateway` | `aws_eip` | Reference | `allocation_id = aws_eip.<name>.id` |
| `aws_nat_gateway` | `aws_subnet` | Network | `subnet_id = aws_subnet.<name>.id` |
| `aws_route_table_association` | `aws_subnet` | Network | `subnet_id = aws_subnet.<name>.id` |
| `aws_route_table_association` | `aws_route_table` | Reference | `route_table_id = aws_route_table.<name>.id` |

### 7.4 VPC Containment Rules

When a node is visually placed inside a VPC or Subnet container node:

```
VPC Container → child nodes automatically get:
  - vpc_id = aws_vpc.<parent_name>.id

Subnet Container → child nodes automatically get:
  - subnet_id = aws_subnet.<parent_name>.id
  - (VPC reference inherited from subnet's parent)
```

The containment is determined by `parentNodeId` in the data model, set when a node is dropped inside or moved into a container.

### 7.5 Security Group Auto-Wiring

When a network edge connects two resources through a security group:

```hcl
# If EC2 (port 443) → ALB connection exists, generate:
resource "aws_security_group_rule" "ec2_to_alb_ingress" {
  type                     = "ingress"
  from_port                = 443
  to_port                  = 443
  protocol                 = "tcp"
  security_group_id        = aws_security_group.alb_sg.id
  source_security_group_id = aws_security_group.ec2_sg.id
}
```

Edge `ConfigJson` can specify port/protocol for SG rule generation.

### 7.6 IAM Auto-Generation

When an IAM edge connects a service to an IAM role:

```hcl
# Lambda → IAM Role edge generates assume_role_policy:
resource "aws_iam_role" "lambda_execution" {
  name = "lambda-execution-role"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Action = "sts:AssumeRole"
        Effect = "Allow"
        Principal = {
          Service = "lambda.amazonaws.com"  # Derived from connected service type
        }
      }
    ]
  })
}
```

Service-to-principal mapping:
| Resource Type | Service Principal |
|---|---|
| `aws_lambda_function` | `lambda.amazonaws.com` |
| `aws_ecs_task_definition` | `ecs-tasks.amazonaws.com` |
| `aws_instance` | `ec2.amazonaws.com` |
| `aws_eks_cluster` | `eks.amazonaws.com` |

### 7.7 Variables Extraction

Properties marked as `extractAsVariable: true` or `sensitive: true` in the schema are extracted:

```hcl
# variables.tf
variable "region" {
  description = "AWS region for resource deployment"
  type        = string
  default     = "us-east-1"
}

variable "db_password" {
  description = "Password for RDS instance"
  type        = string
  sensitive   = true
}

variable "instance_type" {
  description = "EC2 instance type"
  type        = string
  default     = "t3.micro"
}
```

Default extraction candidates:
- `region` (always)
- `instance_type`, `node_type` (compute sizing)
- `password`, `master_password` (always, sensitive)
- `key_name` (SSH keys)
- `ami` (image IDs)
- Environment-specific values (CIDR blocks, domain names)

### 7.8 Outputs Generation

Key resource attributes are auto-exported:

```hcl
# outputs.tf
output "vpc_id" {
  description = "ID of the main VPC"
  value       = aws_vpc.main.id
}

output "alb_dns_name" {
  description = "DNS name of the application load balancer"
  value       = aws_lb.web.dns_name
}

output "rds_endpoint" {
  description = "Connection endpoint for the RDS instance"
  value       = aws_db_instance.primary.endpoint
}
```

Auto-output rules:
- VPC: `id`, `cidr_block`
- ALB/NLB: `dns_name`, `arn`
- RDS: `endpoint`, `port`
- EC2: `public_ip` (if public), `private_ip`
- S3: `bucket`, `arn`
- Lambda: `arn`, `invoke_arn`
- CloudFront: `domain_name`

### 7.9 File Organization

Generated files follow this structure:

| File | Contents |
|---|---|
| `providers.tf` | AWS provider block with region variable, required_providers |
| `terraform.tf` | Terraform block with required_version, backend config |
| `variables.tf` | All extracted input variables |
| `outputs.tf` | All auto-generated outputs |
| `main.tf` | All resource blocks (if `separateFiles: false`) |
| `compute.tf` | EC2, Lambda, ECS, EKS resources (if `separateFiles: true`) |
| `storage.tf` | S3, EBS, EFS resources |
| `database.tf` | RDS, DynamoDB, ElastiCache resources |
| `networking.tf` | VPC, Subnet, SG, IGW, NAT, Route, LB resources |
| `iam.tf` | IAM roles, policies, attachments |
| `messaging.tf` | SQS, SNS, EventBridge resources |
| `monitoring.tf` | CloudWatch resources |



---

## 8. Non-Functional Requirements

### 8.1 Performance

| Metric | Target | Measurement |
|---|---|---|
| Canvas render (initial load) | < 500ms for designs with ≤ 50 nodes | Time from route mount to interactive |
| Canvas render (large designs) | < 2s for designs with 100+ nodes | Time from route mount to interactive |
| Node drag responsiveness | 60fps during drag operations | No dropped frames |
| Code generation (client-side preview) | < 200ms for ≤ 50 nodes | Debounced, measured from trigger |
| Code generation (server-side full) | < 2s for ≤ 100 nodes | API response time |
| Save operation | < 1s for typical designs (≤ 50 nodes) | API round-trip |
| Schema loading | < 300ms (cached), < 1s (cold) | From Redis / first fetch |
| Auto-layout computation | < 3s for 100 nodes | ELK/dagre algorithm runtime |

**Optimization Strategies:**
- React Flow `nodesDraggable` virtualization for off-screen nodes
- Memoized node/edge components with `React.memo`
- Debounced code regeneration (300ms)
- Web Worker for HCL generation on large designs
- Redis caching for schemas (1 hour TTL)
- Incremental save (only changed nodes/edges) via PATCH endpoint (future optimization)

### 8.2 Auto-Save

- Trigger: 30 seconds after last modification (configurable)
- Skip if no changes since last save (`isDirty` flag)
- Visual indicator: subtle "Saving..." → "Saved at HH:MM" in toolbar
- Failure handling: retry 3 times with exponential backoff, then show persistent error toast
- Conflict detection: if server returns 409, prompt user to reload or force-save

### 8.3 Undo/Redo

- Stack depth: 50 levels (configurable)
- Granularity: each discrete action is one undo level
  - Add node → undo removes it
  - Move node → undo restores position
  - Edit property → undo restores previous value (debounced — groups rapid edits within 1s)
  - Add edge → undo removes it
  - Delete node → undo restores node + connected edges
  - Bulk operations → single undo level
- Implementation: immutable snapshots stored in Zustand with structural sharing
- Memory management: snapshots are diffed (only store changed portions)

### 8.4 Responsive Layout

- Minimum supported width: 1280px
- Panel layout:
  - Left palette: 240px default, collapsible to 48px (icons only)
  - Right properties: 320px default, collapsible to 0
  - Bottom code preview: 200px default, collapsible to 32px (tab bar only)
  - Center canvas: fills remaining space (min 600px)
- Panel resize: drag handles between panels, persisted to localStorage
- Breakpoints:
  - ≥ 1920px: all panels open by default
  - 1280–1919px: code preview collapsed by default
  - < 1280px: warning banner "Designer works best on wider screens"

### 8.5 Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+S` | Save design |
| `Ctrl+Z` | Undo |
| `Ctrl+Shift+Z` / `Ctrl+Y` | Redo |
| `Delete` / `Backspace` | Delete selected nodes/edges |
| `Ctrl+A` | Select all nodes |
| `Ctrl+D` | Duplicate selected nodes |
| `Ctrl+C` / `Ctrl+V` | Copy/paste nodes (within same design) |
| `Escape` | Deselect all / close panels |
| `Ctrl+F` | Focus palette search |
| `Ctrl+E` | Toggle code preview |
| `Ctrl+Shift+E` | Export design |
| `Ctrl++` / `Ctrl+-` | Zoom in/out |
| `Ctrl+0` | Fit canvas to viewport |
| `Space` + drag | Pan canvas |
| `Tab` | Cycle focus between panels |

### 8.6 Accessibility

- All interactive nodes have `role="button"` and descriptive `aria-label`
- Focus ring visible on all focusable elements
- Canvas navigation via keyboard (arrow keys move selected node)
- Screen reader announcements for:
  - Node added/removed
  - Edge connected/disconnected
  - Validation errors
  - Save status changes
- High contrast mode support (CSS custom properties for all colors)
- Reduced motion: disable animated edges when `prefers-reduced-motion` is set
- Panel landmarks with `role="region"` and `aria-label`

---

## 9. Security

### 9.1 Authorization Model

| Action | Required Role | Scope |
|---|---|---|
| View designs list | Viewer, Operator, Admin | Organization |
| View design detail | Viewer, Operator, Admin | Organization |
| Create design | Operator, Admin | Organization |
| Edit design (save) | Operator, Admin | Organization (own or any for Admin) |
| Delete design | Operator, Admin | Organization (own or any for Admin) |
| Generate code (preview) | Viewer, Operator, Admin | Organization |
| Export to workspace | Operator, Admin | Organization + Workspace access |
| Export to filesystem | Operator, Admin | Organization (Tauri desktop only) |
| Manage resource schemas | Platform Admin | Global |

### 9.2 Data Security

- **No secrets in generated code:** All sensitive values (passwords, API keys, tokens) are extracted to `variable` blocks with `sensitive = true`. The generated `.tf` files never contain actual secret values.
- **ConfigJson sanitization:** Before persisting `ConfigJson` to the database, validate that no known secret patterns are stored in plain text. Warn users if they attempt to save values matching secret patterns (AWS key format, password fields).
- **Export path validation:**
  - Filesystem exports (Tauri): validate target directory is within allowed paths (user home directory, workspace directories). Reject paths like `/etc`, `/usr`, `C:\Windows`, etc.
  - VCS exports: validate target repository is connected to the organization.
- **Input validation:**
  - All string inputs sanitized (XSS prevention)
  - Resource names validated against Terraform naming rules (`^[a-zA-Z_][a-zA-Z0-9_-]*$`)
  - CIDR inputs validated for format
  - JSON config validated against resource schema before save

### 9.3 Multi-Tenancy Isolation

- All database queries include `OrganizationId` filter (enforced at repository level)
- Row-level security policies on PostgreSQL as defense-in-depth
- Redis cache keys namespaced by organization: `designer:{orgId}:design:{designId}`
- API middleware validates `OrganizationId` claim from JWT matches requested resource

### 9.4 Audit Trail

- All design CRUD operations logged to platform audit log
- Export operations logged with target path and file list
- Design version history provides change attribution (who changed what, when)

---

## 10. Future Phases

### 10.1 Phase 2: Import & Multi-Cloud

**Target:** Q1 2027

| Feature | Description |
|---|---|
| HCL Import | Parse existing `.tf` files → reconstruct visual diagram with nodes, edges, and containment |
| Partial Import | Select specific resources from a file to import; skip others |
| Drift Detection | Compare visual design against actual `.tf` files; highlight discrepancies |
| Azure Support | Add Azure resource schemas (VNet, App Service, Azure SQL, AKS, etc.) |
| GCP Support | Add GCP resource schemas (VPC, GCE, Cloud Run, Cloud SQL, GKE, etc.) |
| Custom Modules | Represent Terraform modules as single nodes with input/output ports |
| Module Marketplace | Browse and drag community/private modules onto canvas |
| Collaboration | Real-time multi-user editing (WebSocket-based CRDT or OT) |

### 10.2 Phase 3: AI & Cost Intelligence

**Target:** Q3 2027

| Feature | Description |
|---|---|
| Natural Language → Diagram | "Create a serverless API with Lambda, API Gateway, DynamoDB, and SQS" → generates design |
| Architecture Suggestions | AI recommends improvements (e.g., "Add a read replica for your RDS", "Consider CloudFront for your S3 bucket") |
| Security Posture | Automated security review of design (public access, encryption, least privilege) |
| Cost Estimation | Show estimated monthly cost per node and total; update in real-time as config changes |
| Cost Optimization | AI suggests cheaper alternatives (e.g., "Switch to Graviton instance type") |
| Drift Visualization | Overlay actual infra state (from Terraform state file) on design; highlight drift |
| Template Library | Pre-built architecture patterns (3-tier web, serverless API, data pipeline, etc.) |
| Compliance Checks | Validate design against org policies (e.g., "All S3 buckets must have encryption enabled") |

---

## 11. Backend Architecture (Clean Architecture Mapping)

### 11.1 Domain Layer

```
Domain/
├── Entities/
│   ├── InfraDesign.cs
│   ├── DesignNode.cs
│   ├── DesignEdge.cs
│   └── DesignVersion.cs
├── Enums/
│   ├── DesignStatus.cs
│   ├── EdgeType.cs
│   └── ServiceCategory.cs
├── ValueObjects/
│   ├── CanvasPosition.cs
│   ├── NodeDimensions.cs
│   └── TerraformResourceIdentifier.cs
└── Events/
    ├── DesignCreatedEvent.cs
    ├── DesignUpdatedEvent.cs
    ├── DesignExportedEvent.cs
    └── DesignValidatedEvent.cs
```

### 11.2 Application Layer

```
Application/
├── Designer/
│   ├── Commands/
│   │   ├── CreateDesign/
│   │   │   ├── CreateDesignCommand.cs
│   │   │   ├── CreateDesignCommandHandler.cs
│   │   │   └── CreateDesignCommandValidator.cs
│   │   ├── UpdateDesign/
│   │   ├── DeleteDesign/
│   │   ├── GenerateTerraform/
│   │   │   ├── GenerateTerraformCommand.cs
│   │   │   ├── GenerateTerraformCommandHandler.cs
│   │   │   └── HclGeneratorService.cs
│   │   ├── ExportDesign/
│   │   └── ValidateDesign/
│   ├── Queries/
│   │   ├── GetDesign/
│   │   ├── ListDesigns/
│   │   ├── GetResourceSchema/
│   │   └── ListResourceSchemas/
│   ├── DTOs/
│   │   ├── DesignDto.cs
│   │   ├── DesignNodeDto.cs
│   │   ├── DesignEdgeDto.cs
│   │   ├── GeneratedFileDto.cs
│   │   ├── ValidationResultDto.cs
│   │   └── ResourceSchemaDto.cs
│   └── Interfaces/
│       ├── IDesignRepository.cs
│       ├── IHclGenerator.cs
│       ├── IResourceSchemaProvider.cs
│       ├── IDesignValidator.cs
│       └── IDesignExporter.cs
```

### 11.3 Infrastructure Layer

```
Infrastructure/
├── Persistence/
│   ├── Configurations/
│   │   ├── InfraDesignConfiguration.cs
│   │   ├── DesignNodeConfiguration.cs
│   │   ├── DesignEdgeConfiguration.cs
│   │   └── DesignVersionConfiguration.cs
│   └── Repositories/
│       └── DesignRepository.cs
├── Services/
│   ├── HclGenerator/
│   │   ├── HclGeneratorService.cs
│   │   ├── ResourceBlockBuilder.cs
│   │   ├── ReferenceResolver.cs
│   │   ├── VariableExtractor.cs
│   │   └── OutputGenerator.cs
│   ├── ResourceSchemaProvider.cs (loads from embedded JSON, caches in Redis)
│   ├── DesignValidator.cs
│   ├── DesignExporter/
│   │   ├── FileSystemExporter.cs
│   │   ├── WorkspaceExporter.cs
│   │   └── VcsExporter.cs
│   └── ThumbnailGenerator.cs
└── Schemas/
    ├── aws-compute.json
    ├── aws-storage.json
    ├── aws-database.json
    ├── aws-networking.json
    ├── aws-iam.json
    ├── aws-messaging.json
    └── aws-monitoring.json
```

### 11.4 API Layer

```
Api/
├── Controllers/
│   └── DesignerController.cs
├── Models/
│   ├── CreateDesignRequest.cs
│   ├── UpdateDesignRequest.cs
│   ├── GenerateRequest.cs
│   └── ExportRequest.cs
└── Hubs/
    └── DesignerHub.cs (SignalR — future real-time collaboration)
```

---

## 12. Testing Strategy

### 12.1 Backend Tests

| Layer | Type | Coverage Target |
|---|---|---|
| Domain | Unit tests | 95% — entity behavior, value objects, enums |
| Application | Unit tests | 90% — command/query handlers, validators, HCL generation logic |
| Infrastructure | Integration tests | 80% — repository queries, schema loading, export services |
| API | Integration tests | 85% — endpoint contracts, auth, validation |
| HCL Generator | Snapshot tests | 100% of supported resources — golden file comparison |

### 12.2 Frontend Tests

| Component | Type | Coverage Target |
|---|---|---|
| Store (Zustand) | Unit tests (vitest) | 90% — all actions, undo/redo, state transitions |
| HCL Generator (client) | Unit tests | 95% — snapshot tests for all resource types |
| Property forms | Component tests (Testing Library) | 85% — form rendering, validation, submission |
| Canvas interactions | Component tests | 75% — drag/drop, connect, select |
| Full designer flow | E2E tests (Playwright) | Key workflows — create, configure, generate, export |

### 12.3 HCL Generation Testing

```
tests/
├── hcl-snapshots/
│   ├── single-ec2.tf.expected
│   ├── vpc-with-subnets.tf.expected
│   ├── 3-tier-web-app.tf.expected
│   ├── serverless-api.tf.expected
│   └── full-network-stack.tf.expected
```

Each snapshot test:
1. Creates a design with specific nodes/edges programmatically
2. Runs HCL generation
3. Compares output against golden `.tf.expected` file
4. Runs `terraform fmt -check` on output
5. Runs `terraform validate` with mock provider (where feasible)

---

## 13. Migration & Deployment

### 13.1 Database Migrations

```sql
-- Migration: 20260702_001_CreateDesignerTables

CREATE TABLE infra_designs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name VARCHAR(200) NOT NULL,
    organization_id UUID NOT NULL REFERENCES organizations(id),
    workspace_id UUID REFERENCES workspaces(id),
    created_by UUID NOT NULL REFERENCES users(id),
    description VARCHAR(2000),
    canvas_json JSONB NOT NULL DEFAULT '{}',
    thumbnail_url VARCHAR(500),
    status VARCHAR(20) NOT NULL DEFAULT 'Draft',
    last_generated_hash VARCHAR(64),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE design_nodes (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    design_id UUID NOT NULL REFERENCES infra_designs(id) ON DELETE CASCADE,
    resource_type VARCHAR(100) NOT NULL,
    label VARCHAR(200) NOT NULL,
    position_x DOUBLE PRECISION NOT NULL DEFAULT 0,
    position_y DOUBLE PRECISION NOT NULL DEFAULT 0,
    width DOUBLE PRECISION,
    height DOUBLE PRECISION,
    parent_node_id UUID REFERENCES design_nodes(id) ON DELETE SET NULL,
    config_json JSONB NOT NULL DEFAULT '{}',
    terraform_resource_name VARCHAR(100) NOT NULL,
    is_valid BOOLEAN NOT NULL DEFAULT false,
    validation_errors JSONB,
    z_index INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE design_edges (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    design_id UUID NOT NULL REFERENCES infra_designs(id) ON DELETE CASCADE,
    source_node_id UUID NOT NULL REFERENCES design_nodes(id) ON DELETE CASCADE,
    target_node_id UUID NOT NULL REFERENCES design_nodes(id) ON DELETE CASCADE,
    edge_type VARCHAR(20) NOT NULL,
    label VARCHAR(200),
    source_handle VARCHAR(50),
    target_handle VARCHAR(50),
    config_json JSONB
);

CREATE TABLE design_versions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    design_id UUID NOT NULL REFERENCES infra_designs(id) ON DELETE CASCADE,
    version_number INTEGER NOT NULL,
    snapshot_json JSONB NOT NULL,
    change_description VARCHAR(500),
    created_by UUID NOT NULL REFERENCES users(id),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Indexes
CREATE INDEX ix_infra_designs_organization_id ON infra_designs(organization_id);
CREATE INDEX ix_infra_designs_workspace_id ON infra_designs(workspace_id);
CREATE INDEX ix_infra_designs_created_by ON infra_designs(created_by);
CREATE INDEX ix_infra_designs_status ON infra_designs(status);
CREATE INDEX ix_design_nodes_design_id ON design_nodes(design_id);
CREATE INDEX ix_design_nodes_parent_node_id ON design_nodes(parent_node_id);
CREATE INDEX ix_design_edges_design_id ON design_edges(design_id);
CREATE INDEX ix_design_edges_source_node_id ON design_edges(source_node_id);
CREATE INDEX ix_design_edges_target_node_id ON design_edges(target_node_id);
CREATE INDEX ix_design_versions_design_id ON design_versions(design_id);

-- Unique constraints
CREATE UNIQUE INDEX uq_design_nodes_design_terraform_name
    ON design_nodes(design_id, terraform_resource_name);
CREATE UNIQUE INDEX uq_design_versions_design_version
    ON design_versions(design_id, version_number);
```

### 13.2 Feature Flag

Deploy behind feature flag `feature.designer.enabled`:
- Allow gradual rollout by organization
- Kill switch for production issues
- A/B testing for UX improvements

### 13.3 Rollout Plan

1. **Alpha** (internal): Deploy to dev org, dogfood for 2 weeks
2. **Beta** (invited): Enable for 10 partner organizations, gather feedback
3. **GA**: Enable for all organizations, announce in changelog

---

## 14. Dependencies & Risks

### 14.1 Technical Dependencies

| Dependency | Risk | Mitigation |
|---|---|---|
| React Flow (`@xyflow/react`) | Major version changes could break canvas | Pin major version, monitor releases |
| AWS provider schema changes | New resource args not in our schemas | Quarterly schema update process; automated diff detection |
| Terraform HCL syntax evolution | New syntax constructs (moved blocks, etc.) | Track Terraform changelog; version-specific generation |
| PostgreSQL JSONB performance | Large `config_json` / `snapshot_json` blobs | Monitor query performance; consider extracting hot paths to columns |

### 14.2 Risks & Mitigations

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| HCL generation produces invalid code | Medium | High | Comprehensive snapshot tests; `terraform validate` in CI; user-reported error feedback loop |
| Performance degradation on large designs (100+ nodes) | Medium | Medium | Virtualization, Web Workers, performance budget monitoring |
| Schema maintenance burden (25+ services × updates) | High | Medium | Automate schema generation from Terraform provider schema; quarterly review |
| Users expect parity with full Terraform | Medium | Low | Clear documentation of supported features; graceful fallback for unsupported args |
| Concurrent editing conflicts | Low | Medium | Optimistic locking now; real-time collaboration (Phase 2) |

---

## 15. Success Metrics

| Metric | Target (6 months post-GA) |
|---|---|
| Designs created per month | 500+ across all organizations |
| Export-to-workspace conversion rate | > 40% of designs are exported |
| Generated code validation pass rate | > 95% pass `terraform validate` |
| Average nodes per design | > 8 (indicates meaningful usage) |
| User satisfaction (in-app survey) | > 4.0 / 5.0 |
| Time to first successful export | < 15 minutes for new users |
| Canvas performance (P95 frame time) | < 16ms (60fps) for designs ≤ 50 nodes |

---

*End of specification.*
