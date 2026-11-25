import { fetchApi } from './http';
import type { PagedResult } from './types';

export interface ModuleDto { id: string; name: string; namespace: string; provider: string; description: string; latestVersion: string; downloadCount: number; createdAt: string; }
export interface ModuleDetailDto extends ModuleDto { versions: { version: string; publishedAt: string; downloads: number }[]; inputs: { name: string; type: string; description: string; default?: string; required: boolean }[]; outputs: { name: string; description: string }[]; providers: string[]; resourceTypes: string[]; readme?: string; sourceRef: string; }

export function searchModules(query?: string, page?: number, pageSize?: number) { const p = new URLSearchParams(); if (query) p.set('query', query); if (page) p.set('page', String(page)); if (pageSize) p.set('pageSize', String(pageSize)); return fetchApi<PagedResult<ModuleDto>>(`/api/v1/registry/modules?${p}`); }
export function getModuleDetail(id: string) { return fetchApi<ModuleDetailDto>(`/api/v1/registry/modules/${id}`); }
