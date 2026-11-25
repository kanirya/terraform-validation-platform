import React from 'react';
import styles from './SkeletonScreen.module.css';

export type SkeletonVariant = 'card' | 'table' | 'detail' | 'run-list' | 'custom' | 'workspace-list' | 'run-detail' | 'state-list';

export interface SkeletonScreenProps {
  variant: SkeletonVariant;
  rows?: number;
  columns?: number;
  className?: string;
  children?: React.ReactNode; // For custom variant
}

const Rect: React.FC<{ width: string; height: string }> = ({ width, height }) => (
  <div className={styles.rect} style={{ width, height }} aria-hidden="true" />
);

const CardSkeleton: React.FC<{ rows?: number; columns?: number }> = ({ rows = 2, columns = 3 }) => (
  <div className={styles.grid} style={{ gridTemplateColumns: `repeat(${columns}, 1fr)` }}>
    {Array.from({ length: rows * columns }).map((_, i) => (
      <div key={i} className={styles.card}>
        <Rect width="60%" height="16px" />
        <Rect width="40%" height="12px" />
        <Rect width="80%" height="12px" />
        <Rect width="30%" height="20px" />
      </div>
    ))}
  </div>
);

const TableSkeleton: React.FC<{ rows?: number; columns?: number }> = ({ rows = 5, columns = 4 }) => (
  <div className={styles.container}>
    <div className={styles.tableHeader}>
      {Array.from({ length: columns }).map((_, i) => (
        <Rect key={i} width="100px" height="14px" />
      ))}
    </div>
    {Array.from({ length: rows }).map((_, i) => (
      <div key={i} className={styles.row}>
        {Array.from({ length: columns }).map((_, j) => (
          <Rect key={j} width={j === 0 ? '140px' : '100px'} height="14px" />
        ))}
      </div>
    ))}
  </div>
);

const DetailSkeleton: React.FC = () => (
  <div className={styles.container}>
    <Rect width="40%" height="24px" />
    <Rect width="60%" height="14px" />
    <div className={styles.detailBlock}>
      <Rect width="100%" height="48px" />
      <Rect width="100%" height="120px" />
    </div>
    <div className={styles.detailBlock}>
      <Rect width="30%" height="14px" />
      <Rect width="100%" height="80px" />
    </div>
  </div>
);

const RunListSkeleton: React.FC<{ rows?: number }> = ({ rows = 5 }) => (
  <div className={styles.container}>
    {Array.from({ length: rows }).map((_, i) => (
      <div key={i} className={styles.row}>
        <Rect width="80px" height="14px" />
        <Rect width="60px" height="22px" />
        <Rect width="120px" height="14px" />
        <Rect width="80px" height="14px" />
      </div>
    ))}
  </div>
);

const CustomSkeleton: React.FC<{ children?: React.ReactNode }> = ({ children }) => (
  <div className={styles.container}>
    {children}
  </div>
);

// Legacy variants for backward compatibility
const WorkspaceListSkeleton: React.FC = () => (
  <div className={styles.grid} style={{ gridTemplateColumns: 'repeat(3, 1fr)' }}>
    {Array.from({ length: 6 }).map((_, i) => (
      <div key={i} className={styles.card}>
        <Rect width="60%" height="16px" />
        <Rect width="40%" height="12px" />
        <Rect width="80%" height="12px" />
        <Rect width="30%" height="20px" />
      </div>
    ))}
  </div>
);

const RunDetailSkeleton: React.FC = () => (
  <div className={styles.container}>
    <div className={styles.row}>
      {Array.from({ length: 6 }).map((_, i) => (
        <Rect key={i} width="80px" height="32px" />
      ))}
    </div>
    <Rect width="100%" height="48px" />
    <Rect width="100%" height="200px" />
    <Rect width="100%" height="120px" />
  </div>
);

const StateListSkeleton: React.FC = () => (
  <div className={styles.container}>
    <Rect width="50%" height="16px" />
    {Array.from({ length: 4 }).map((_, i) => (
      <div key={i} className={styles.row}>
        <Rect width="200px" height="14px" />
        <Rect width="120px" height="14px" />
      </div>
    ))}
  </div>
);

export const SkeletonScreen: React.FC<SkeletonScreenProps> = ({ variant, rows, columns, className, children }) => {
  const renderVariant = () => {
    switch (variant) {
      case 'card':
        return <CardSkeleton rows={rows} columns={columns} />;
      case 'table':
        return <TableSkeleton rows={rows} columns={columns} />;
      case 'detail':
        return <DetailSkeleton />;
      case 'run-list':
        return <RunListSkeleton rows={rows} />;
      case 'custom':
        return <CustomSkeleton>{children}</CustomSkeleton>;
      case 'workspace-list':
        return <WorkspaceListSkeleton />;
      case 'run-detail':
        return <RunDetailSkeleton />;
      case 'state-list':
        return <StateListSkeleton />;
      default:
        return <DetailSkeleton />;
    }
  };

  return (
    <div className={className} role="status" aria-label="Loading content">
      {renderVariant()}
    </div>
  );
};

export default SkeletonScreen;
