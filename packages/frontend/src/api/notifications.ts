import { fetchApi } from './http';

export interface NotificationDto { id: string; userId: string; eventType: string; title: string; message: string; resourceType: string; resourceId: string; workspaceId?: string; isRead: boolean; createdAt: string; }

export function getNotifications(limit?: number, unreadOnly?: boolean) { const p = new URLSearchParams(); if (limit) p.set('limit', String(limit)); if (unreadOnly) p.set('unreadOnly', 'true'); const qs = p.toString(); return fetchApi<NotificationDto[]>(`/api/v1/notifications${qs ? `?${qs}` : ''}`); }
export async function getUnreadCount() { const r = await fetchApi<{ count: number }>('/api/v1/notifications/unread-count'); return r.count; }
export function markAsRead(id: string) { return fetchApi<void>(`/api/v1/notifications/${id}/read`, { method: 'PUT' }); }
export function markAllAsRead() { return fetchApi<void>('/api/v1/notifications/read-all', { method: 'PUT' }); }
export function getNotificationPreferences() { return fetchApi<Record<string, boolean>>('/api/v1/notification-preferences'); }
export function updateNotificationPreferences(prefs: Record<string, boolean>) { return fetchApi<void>('/api/v1/notification-preferences', { method: 'PUT', body: JSON.stringify(prefs) }); }
