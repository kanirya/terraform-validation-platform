import { fetchApi } from './http';
import type { PagedResult } from './types';

export interface WebhookDto { id: string; url: string; secret?: string; events: string[]; scope: string; scopeId?: string; active: boolean; createdAt: string; }
export interface WebhookDeliveryDto { id: string; webhookId: string; eventId: string; eventType: string; attempt: number; status: string; httpStatus?: number; error?: string; requestPayload?: string; createdAt: string; }

export function registerWebhook(data: { url: string; secret: string; events: string[]; scope: string; scopeId?: string }) { return fetchApi<WebhookDto>('/api/v1/webhooks', { method: 'POST', body: JSON.stringify(data) }); }
export function listWebhooks(scope?: string, scopeId?: string) { const p = new URLSearchParams(); if (scope) p.set('scope', scope); if (scopeId) p.set('scopeId', scopeId); return fetchApi<WebhookDto[]>(`/api/v1/webhooks?${p}`); }
export function getWebhook(id: string) { return fetchApi<WebhookDto>(`/api/v1/webhooks/${id}`); }
export function updateWebhook(id: string, data: Record<string, any>) { return fetchApi<WebhookDto>(`/api/v1/webhooks/${id}`, { method: 'PUT', body: JSON.stringify(data) }); }
export function deleteWebhook(id: string) { return fetchApi<void>(`/api/v1/webhooks/${id}`, { method: 'DELETE' }); }
export function getWebhookDeliveries(webhookId: string, page?: number, pageSize?: number) { const p = new URLSearchParams(); if (page) p.set('page', String(page)); if (pageSize) p.set('pageSize', String(pageSize)); return fetchApi<PagedResult<WebhookDeliveryDto>>(`/api/v1/webhooks/${webhookId}/deliveries?${p}`); }
