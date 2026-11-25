import React, { useMemo, useState } from 'react';
import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import {
  getWorkspacePromotions,
  getPromotionChain,
  initiatePromotion,
  approvePromotion,
  rejectPromotion,
  listWorkspaces,
  type PromotionDto,
  type WorkspaceDetail,
} from '../../api/client';
import styles from './PromotionPanel.module.css';

interface Props {
  /** Workspace the current run belongs to. */
  workspaceId: string;
  /** The current run id (promotions are anchored on runs). */
  runId: string;
  /** True when the current run was successfully applied (Requirement 8.1). */
  canPromote: boolean;
  /** True when the current user may approve/reject (operator/admin). */
  canReview: boolean;
  /** Environment tier of the current run, used to seed the chain view. */
  sourceEnvironment?: string;
}

const TIER_ORDER = ['development', 'staging', 'production'];

function normTier(env?: string | null): string {
  const e = (env ?? '').toLowerCase();
  if (e.startsWith('dev')) return 'development';
  if (e.startsWith('stag')) return 'staging';
  if (e.startsWith('prod')) return 'production';
  return e || 'unknown';
}

function tierLabel(t: string): string {
  return t.charAt(0).toUpperCase() + t.slice(1);
}

function statusClass(status: string): string {
  switch (status) {
    case 'approved': return styles.stApproved;
    case 'applied': return styles.stApplied;
    case 'rejected': return styles.stRejected;
    case 'pending': return styles.stPending;
    default: return styles.stPending;
  }
}

export const PromotionPanel: React.FC<Props> = ({ workspaceId, runId, canPromote, canReview, sourceEnvironment }) => {
  const qc = useQueryClient();
  const [targetWsId, setTargetWsId] = useState('');
  const [rejectingId, setRejectingId] = useState<string | null>(null);
  const [rejectReason, setRejectReason] = useState('');
  const [actionError, setActionError] = useState<string | null>(null);

  const { data: promotions = [], isLoading } = useQuery({
    queryKey: ['workspace-promotions', workspaceId],
    queryFn: () => getWorkspacePromotions(workspaceId),
    enabled: !!workspaceId,
    refetchInterval: 15000,
  });

  const { data: workspaces = [] } = useQuery({
    queryKey: ['workspaces-for-promotion'],
    queryFn: () => listWorkspaces(),
    enabled: canPromote,
  });

  // Promotions where this run is the source (outgoing) or target (incoming/awaiting review).
  const related = useMemo(
    () => promotions.filter((p) => p.sourceRunId === runId || p.targetRunId === runId),
    [promotions, runId],
  );
  const anchor = related[0] ?? null;

  const { data: chain = [] } = useQuery({
    queryKey: ['promotion-chain', anchor?.id],
    queryFn: () => getPromotionChain(anchor!.id),
    enabled: !!anchor,
  });

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['workspace-promotions', workspaceId] });
    qc.invalidateQueries({ queryKey: ['promotion-chain'] });
  };

  const promoteMutation = useMutation({
    mutationFn: (targetWorkspaceId: string) => initiatePromotion(runId, targetWorkspaceId),
    onSuccess: () => { setTargetWsId(''); setActionError(null); invalidate(); },
    onError: (e: any) => setActionError(e?.message ?? 'Promotion failed'),
  });

  const approveMutation = useMutation({
    mutationFn: (id: string) => approvePromotion(id),
    onSuccess: () => { setActionError(null); invalidate(); },
    onError: (e: any) => setActionError(e?.message ?? 'Approval failed'),
  });

  const rejectMutation = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) => rejectPromotion(id, reason),
    onSuccess: () => { setRejectingId(null); setRejectReason(''); setActionError(null); invalidate(); },
    onError: (e: any) => setActionError(e?.message ?? 'Rejection failed'),
  });

  // Whether an outgoing promotion from this run is already in-flight (not rejected).
  const outgoing = related.find((p) => p.sourceRunId === runId);
  const hasActiveOutgoing = !!outgoing && outgoing.status !== 'rejected';

  // Candidate target workspaces = every workspace other than the current one.
  const candidates: WorkspaceDetail[] = useMemo(
    () => workspaces.filter((w) => w.id !== workspaceId),
    [workspaces, workspaceId],
  );
  const selectedWs = candidates.find((w) => w.id === targetWsId);
  const promoteLabel = selectedWs ? `Promote to ${tierLabel(normTier(selectedWs.environmentName))}` : 'Promote →';

  // Build the tier status map for the dev -> staging -> production chain view.
  const tierStatus = useMemo(() => {
    const map: Record<string, string> = {};
    const baseTier = normTier(chain[0]?.sourceEnvironment ?? sourceEnvironment);
    if (baseTier && TIER_ORDER.includes(baseTier)) map[baseTier] = canPromote ? 'applied' : 'current';
    const source = chain.length > 0 ? chain : related;
    for (const p of source) {
      const t = normTier(p.targetEnvironment);
      if (TIER_ORDER.includes(t)) map[t] = p.status;
    }
    return map;
  }, [chain, related, sourceEnvironment, canPromote]);

  const showChain = Object.keys(tierStatus).length > 0;

  return (
    <div className={styles.panel}>
      <div className={styles.header}>
        <span className={styles.title}>Promotion Pipeline</span>
        {isLoading && <span className={styles.loading}>Loading…</span>}
      </div>

      {/* Chain visualization: development -> staging -> production */}
      {showChain && (
        <div className={styles.chain}>
          {TIER_ORDER.map((t, i) => {
            const st = tierStatus[t];
            const reached = !!st;
            return (
              <React.Fragment key={t}>
                {i > 0 && <div className={`${styles.chainArrow} ${reached ? styles.chainArrowActive : ''}`}>→</div>}
                <div className={`${styles.chainNode} ${reached ? styles.chainNodeReached : styles.chainNodeMuted}`}>
                  <span className={styles.chainTier}>{tierLabel(t)}</span>
                  {st && (
                    <span className={`${styles.chainStatus} ${statusClass(st)}`}>
                      {st === 'applied' ? '✓ applied' : st === 'current' ? '● current' : st}
                    </span>
                  )}
                </div>
              </React.Fragment>
            );
          })}
        </div>
      )}

      {/* Promote action — enabled only after a successful apply (Requirement 8.1) */}
      {canPromote && !hasActiveOutgoing && (
        <div className={styles.promoteBox}>
          {candidates.length === 0 ? (
            <p className={styles.hint}>No target workspace is configured for promotion.</p>
          ) : (
            <>
              <label className={styles.promoteLabel}>Promote this configuration to:</label>
              <div className={styles.promoteRow}>
                <select
                  className={styles.select}
                  value={targetWsId}
                  onChange={(e) => setTargetWsId(e.target.value)}
                >
                  <option value="">Select target workspace…</option>
                  {candidates.map((w) => (
                    <option key={w.id} value={w.id}>
                      {w.name} ({tierLabel(normTier(w.environmentName))})
                    </option>
                  ))}
                </select>
                <button
                  className={styles.promoteBtn}
                  disabled={!targetWsId || promoteMutation.isPending}
                  onClick={() => promoteMutation.mutate(targetWsId)}
                >
                  {promoteMutation.isPending ? 'Promoting…' : promoteLabel}
                </button>
              </div>
            </>
          )}
        </div>
      )}

      {/* Related promotions with reviewer status (Requirement 8.8) */}
      {related.length > 0 && (
        <div className={styles.promoList}>
          {related.map((p) => (
            <PromotionCard
              key={p.id}
              promotion={p}
              isTarget={p.targetRunId === runId}
              canReview={canReview}
              rejecting={rejectingId === p.id}
              rejectReason={rejectReason}
              onReject={() => setRejectingId(p.id)}
              onCancelReject={() => { setRejectingId(null); setRejectReason(''); }}
              onRejectReasonChange={setRejectReason}
              onApprove={() => approveMutation.mutate(p.id)}
              onConfirmReject={() => rejectMutation.mutate({ id: p.id, reason: rejectReason })}
              approving={approveMutation.isPending}
              rejectingBusy={rejectMutation.isPending}
            />
          ))}
        </div>
      )}

      {actionError && <p className={styles.error}>⚠ {actionError}</p>}

      {!showChain && related.length === 0 && !canPromote && (
        <p className={styles.hint}>Promotion becomes available once this run is successfully applied.</p>
      )}
    </div>
  );
};

interface CardProps {
  promotion: PromotionDto;
  isTarget: boolean;
  canReview: boolean;
  rejecting: boolean;
  rejectReason: string;
  approving: boolean;
  rejectingBusy: boolean;
  onApprove: () => void;
  onReject: () => void;
  onCancelReject: () => void;
  onConfirmReject: () => void;
  onRejectReasonChange: (v: string) => void;
}

const PromotionCard: React.FC<CardProps> = ({
  promotion: p, isTarget, canReview, rejecting, rejectReason, approving, rejectingBusy,
  onApprove, onReject, onCancelReject, onConfirmReject, onRejectReasonChange,
}) => {
  const approvals = p.approvals ?? [];
  const showReviewActions = canReview && p.status === 'pending';
  return (
    <div className={styles.card}>
      <div className={styles.cardHead}>
        <span className={styles.cardRoute}>
          {tierLabel(normTier(p.sourceEnvironment))} → {tierLabel(normTier(p.targetEnvironment))}
        </span>
        <span className={`${styles.badge} ${statusClass(p.status)}`}>{p.status}</span>
        <span className={styles.cardDate}>{new Date(p.createdAt).toLocaleString()}</span>
      </div>

      {isTarget && p.status === 'pending' && (
        <p className={styles.cardNote}>This run is awaiting reviewer approval before it can apply.</p>
      )}

      <div className={styles.reviewers}>
        {approvals.length === 0 ? (
          <span className={styles.awaiting}>
            {p.status === 'pending' ? 'Awaiting reviewer decision…' : 'No recorded reviewer decisions.'}
          </span>
        ) : (
          approvals.map((a) => (
            <span key={a.id} className={styles.reviewer}>
              <span className={`${styles.reviewerDot} ${a.decision === 'approved' ? styles.dotApproved : styles.dotRejected}`} />
              {a.reviewerId.slice(0, 8)}: <strong>{a.decision}</strong>
              {a.reason ? ` — ${a.reason}` : ''}
            </span>
          ))
        )}
      </div>

      {showReviewActions && (
        <div className={styles.actions}>
          {rejecting ? (
            <>
              <input
                className={styles.reasonInput}
                placeholder="Rejection reason (required)"
                value={rejectReason}
                onChange={(e) => onRejectReasonChange(e.target.value)}
              />
              <button
                className={styles.rejectBtn}
                disabled={!rejectReason.trim() || rejectingBusy}
                onClick={onConfirmReject}
              >
                {rejectingBusy ? 'Rejecting…' : 'Confirm Reject'}
              </button>
              <button className={styles.cancelBtn} onClick={onCancelReject}>Cancel</button>
            </>
          ) : (
            <>
              <button className={styles.approveBtn} disabled={approving} onClick={onApprove}>
                {approving ? 'Approving…' : 'Approve'}
              </button>
              <button className={styles.rejectBtn} onClick={onReject}>Reject</button>
            </>
          )}
        </div>
      )}
    </div>
  );
};

export default PromotionPanel;
