import React from 'react';
import styles from './EmptyState.module.css';
import Button from './Button';

export type IllustrationType = 'workspace' | 'run' | 'variable' | 'trigger' | 'drift' | 'generic';

const illustrationEmojis: Record<IllustrationType, string> = {
  workspace: '📦',
  run: '🔄',
  variable: '🔑',
  trigger: '⚡',
  drift: '🔍',
  generic: '📋',
};

export interface EmptyStateProps {
  title: string;
  description: string;
  actionLabel?: string;
  onAction?: () => void;
  icon?: React.ReactNode;
  illustration?: IllustrationType;
  className?: string;
}

export const EmptyState: React.FC<EmptyStateProps> = ({
  title,
  description,
  actionLabel,
  onAction,
  icon,
  illustration,
  className,
}) => {
  const displayIcon = icon ?? (illustration ? illustrationEmojis[illustration] : '📋');

  return (
    <div className={[styles.container, className].filter(Boolean).join(' ')}>
      <div className={styles.iconArea} aria-hidden="true">
        {displayIcon}
      </div>
      <h3 className={styles.title}>{title}</h3>
      <p className={styles.description}>{description}</p>
      {actionLabel && onAction && (
        <Button variant="primary" onClick={onAction}>
          {actionLabel}
        </Button>
      )}
    </div>
  );
};

export default EmptyState;
