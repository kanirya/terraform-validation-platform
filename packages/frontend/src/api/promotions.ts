import { fetchApi } from './http';

/** A single reviewer decision recorded against a promotion. */
export interface PromotionApprovalDto {
  id: string;
  promotionId: string;
  reviewerId: string;
  decision: 'approved' | 'rejected' | string;
  reason?: string | null;
  timestamp: string;
}

/** A promotion linking a source run/workspace to a target run/workspace. */
export interface PromotionDto {
  id: string;
  sourceRunId: string;
  targetRunId?: string | null;
  sourceWorkspaceId: string;
  targetWorkspaceId: string;
  sourceEnvironment: string;
  targetEnvironment: string;
  status: 'pending' | 'approved' | 'rejected' | 'applied' | string;
  initiatedBy: string;
  createdAt: string;
  approvals: PromotionApprovalDto[];
}

/**
 * Initiate a promotion from a successfully applied run into a target workspace.
 * The backend treats the `{id}` path segment as the SOURCE RUN id.
 */
export function initiatePromotion(sourceRunId: string, targetWorkspaceId: string) {
  return fetchApi<PromotionDto>(`/api/v1/workspaces/${sourceRunId}/promote`, {
    method: 'POST',
    body: JSON.stringify({ targetWorkspaceId }),
  });
}

/** Retrieve the full promotion chain (dev -> staging -> production) anchored at a promotion. */
export function getPromotionChain(promotionId: string) {
  return fetchApi<PromotionDto[]>(`/api/v1/promotions/${promotionId}`);
}

/** Retrieve the promotion history for a workspace (as source or target). */
export function getWorkspacePromotions(workspaceId: string) {
  return fetchApi<PromotionDto[]>(`/api/v1/workspaces/${workspaceId}/promotions`);
}

/** Record an approval from the authenticated reviewer. */
export function approvePromotion(promotionId: string) {
  return fetchApi<PromotionDto>(`/api/v1/promotions/${promotionId}/approve`, { method: 'POST' });
}

/** Record a rejection with a required reason from the authenticated reviewer. */
export function rejectPromotion(promotionId: string, reason: string) {
  return fetchApi<PromotionDto>(`/api/v1/promotions/${promotionId}/reject`, {
    method: 'POST',
    body: JSON.stringify({ reason }),
  });
}
