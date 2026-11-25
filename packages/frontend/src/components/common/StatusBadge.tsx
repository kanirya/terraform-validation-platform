import React from 'react';
import type { RunDisplayStatus } from '../../types';
import Badge from './Badge';

export interface StatusBadgeProps {
  status: RunDisplayStatus;
  size?: 'sm' | 'md';
  className?: string;
}

interface StatusStyle {
  color: string;
  bg: string;
}

const STATUS_MAP: Record<RunDisplayStatus, StatusStyle> = {
  Planning:        { color: 'var(--color-info)',    bg: 'var(--badge-info-bg)' },
  Applying:        { color: 'var(--color-info)',    bg: 'var(--badge-info-bg)' },
  Planned:         { color: 'var(--color-warning)', bg: 'var(--badge-warning-bg)' },
  'Policy Checked':{ color: 'var(--color-warning)', bg: 'var(--badge-warning-bg)' },
  'Cost Estimated':{ color: 'var(--color-warning)', bg: 'var(--badge-warning-bg)' },
  Applied:         { color: 'var(--color-success)', bg: 'var(--badge-success-bg)' },
  Errored:         { color: 'var(--color-error)',   bg: 'var(--badge-error-bg)' },
  Discarded:       { color: 'var(--color-neutral)', bg: 'var(--badge-neutral-bg)' },
  Cancelled:       { color: 'var(--color-neutral)', bg: 'var(--badge-neutral-bg)' },
  'Needs Override':{ color: 'var(--color-warning)', bg: 'var(--badge-warning-bg)' },
  'Policy Failed': { color: 'var(--color-error)',   bg: 'var(--badge-error-bg)' },
};

export function getStatusStyle(status: RunDisplayStatus): StatusStyle {
  return STATUS_MAP[status] ?? { color: 'var(--color-neutral)', bg: 'var(--badge-neutral-bg)' };
}

export const StatusBadge: React.FC<StatusBadgeProps> = ({ status, size, className }) => {
  const { color, bg } = getStatusStyle(status);

  return (
    <Badge
      color={color}
      backgroundColor={bg}
      size={size}
      className={className}
    >
      <span aria-label={`Status: ${status}`}>{status}</span>
    </Badge>
  );
};

export default StatusBadge;
