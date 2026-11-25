// Private Module Registry API client.
//
// NOTE: This module is intentionally imported directly (e.g. `../api/registry`)
// rather than through the `./api` barrel to avoid coupling with shared exports.
//
// Backend endpoints (see ModuleRegistryController):
//   GET  /api/v1/registry/modules                      — search/list (query, page, pageSize)
//   GET  /api/v1/registry/modules/{id}                 — detail with versions + metadata
//   GET  /api/v1/registry/modules/{id}/versions/{v}/download — download archive
import { fetchApi, BASE_URL } from './http';

/** Registry host used when rendering Terraform source reference snippets. */
export const REGISTRY_HOST = 'app.example.com';

/** Catalog projection returned by the search endpoint. */
export interface ModuleSummary {
  id: string;
  name: string;
  namespace: string;
  provider: string;
  description?: string | null;
  latestVersion?: string | null;
  downloadCount: number;
  sourceReference: string;
}

/** Paged search response (`ModuleSearchResult`). */
export interface ModuleSearchResult {
  items: ModuleSummary[];
  totalCount: number;
  page: number;
  pageSize: number;
}

/**
 * A single published version as returned by the detail endpoint. Metadata
 * (variables, outputs, providers, resource types) is persisted as JSON strings
 * on the version row and parsed client-side via {@link parseVersionMetadata}.
 */
export interface RegistryModuleVersion {
  id: string;
  moduleId: string;
  version: string;
  archivePath: string;
  archiveSize: number;
  changelog?: string | null;
  readme?: string | null;
  downloadCount: number;
  inputVariablesJson?: string | null;
  outputsJson?: string | null;
  requiredProvidersJson?: string | null;
  resourceTypesJson?: string | null;
  publishedAt: string;
}

/** Full module detail (`RegistryModule`) including all published versions. */
export interface RegistryModuleDetail {
  id: string;
  organizationId: string;
  name: string;
  namespace: string;
  provider: string;
  description?: string | null;
  sourceUrl?: string | null;
  downloadCount: number;
  createdAt: string;
  updatedAt: string;
  versions: RegistryModuleVersion[];
}

/** A module input variable, normalized from stored metadata JSON. */
export interface ModuleVariable {
  name: string;
  type: string;
  description?: string | null;
  default?: string | null;
}

/** A module output, normalized from stored metadata JSON. */
export interface ModuleOutput {
  name: string;
  description?: string | null;
}

/** Parsed, presentation-ready metadata for a single module version. */
export interface ModuleVersionMetadata {
  variables: ModuleVariable[];
  outputs: ModuleOutput[];
  providers: string[];
  resourceTypes: string[];
}

/** Search / list modules with optional text query and pagination. */
export function searchModules(query?: string, page = 1, pageSize = 20): Promise<ModuleSearchResult> {
  const params = new URLSearchParams();
  if (query) params.set('query', query);
  params.set('page', String(page));
  params.set('pageSize', String(pageSize));
  return fetchApi<ModuleSearchResult>(`/api/v1/registry/modules?${params.toString()}`);
}

/** Fetch full module detail including all versions and metadata. */
export function getModuleDetail(id: string): Promise<RegistryModuleDetail> {
  return fetchApi<RegistryModuleDetail>(`/api/v1/registry/modules/${id}`);
}

/** Absolute URL to download a specific module version archive. */
export function moduleVersionDownloadUrl(id: string, version: string): string {
  return `${BASE_URL}/api/v1/registry/modules/${id}/versions/${encodeURIComponent(version)}/download`;
}

/**
 * Builds the copy-to-clipboard Terraform source reference snippet, e.g.
 * `source = "app.example.com/{namespace}/{name}/{provider}"`.
 * Mirrors the server-side `GenerateSourceReference` format.
 */
export function buildSourceReference(module: { namespace: string; name: string; provider: string }): string {
  return `source = "${REGISTRY_HOST}/${module.namespace}/${module.name}/${module.provider}"`;
}

// ── Metadata parsing helpers ──
//
// Version metadata is stored as serialized JSON strings. Depending on the
// serializer configuration the object keys may be PascalCase (Name/Type/...)
// or camelCase (name/type/...), so we read defensively across both.

function pick<T>(obj: Record<string, unknown>, ...keys: string[]): T | undefined {
  for (const key of keys) {
    if (obj[key] !== undefined && obj[key] !== null) return obj[key] as T;
  }
  return undefined;
}

function safeParse<T>(json: string | null | undefined): T | null {
  if (!json) return null;
  try {
    return JSON.parse(json) as T;
  } catch {
    return null;
  }
}

function parseVariables(json: string | null | undefined): ModuleVariable[] {
  const arr = safeParse<Array<Record<string, unknown>>>(json);
  if (!Array.isArray(arr)) return [];
  return arr.map((raw) => ({
    name: pick<string>(raw, 'name', 'Name') ?? '',
    type: pick<string>(raw, 'type', 'Type') ?? 'string',
    description: pick<string>(raw, 'description', 'Description') ?? null,
    default: pick<string>(raw, 'default', 'Default') ?? null,
  }));
}

function parseOutputs(json: string | null | undefined): ModuleOutput[] {
  const arr = safeParse<Array<Record<string, unknown>>>(json);
  if (!Array.isArray(arr)) return [];
  return arr.map((raw) => ({
    name: pick<string>(raw, 'name', 'Name') ?? '',
    description: pick<string>(raw, 'description', 'Description') ?? null,
  }));
}

function parseStringList(json: string | null | undefined): string[] {
  const arr = safeParse<unknown[]>(json);
  if (!Array.isArray(arr)) return [];
  return arr.filter((x): x is string => typeof x === 'string');
}

/** Normalizes a version's stored metadata JSON into presentation-ready lists. */
export function parseVersionMetadata(version: RegistryModuleVersion | undefined | null): ModuleVersionMetadata {
  return {
    variables: parseVariables(version?.inputVariablesJson),
    outputs: parseOutputs(version?.outputsJson),
    providers: parseStringList(version?.requiredProvidersJson),
    resourceTypes: parseStringList(version?.resourceTypesJson),
  };
}

/**
 * Compares two semantic-ish versions (MAJOR.MINOR.PATCH). Non-numeric parts
 * sort as 0. Returns positive when `a` is newer than `b`.
 */
export function compareVersions(a: string, b: string): number {
  const pa = a.split('.');
  const pb = b.split('.');
  for (let i = 0; i < 3; i++) {
    const na = parseInt(pa[i] ?? '0', 10) || 0;
    const nb = parseInt(pb[i] ?? '0', 10) || 0;
    if (na !== nb) return na - nb;
  }
  return 0;
}

/** Returns versions sorted newest-first (by semver, then publish date). */
export function sortVersionsDescending(versions: RegistryModuleVersion[]): RegistryModuleVersion[] {
  return [...versions].sort((a, b) => {
    const cmp = compareVersions(b.version, a.version);
    if (cmp !== 0) return cmp;
    return new Date(b.publishedAt).getTime() - new Date(a.publishedAt).getTime();
  });
}
