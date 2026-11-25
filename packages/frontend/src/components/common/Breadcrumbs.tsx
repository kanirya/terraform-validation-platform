import React from 'react';
import { Link } from 'react-router-dom';
import styles from './Breadcrumbs.module.css';

export interface BreadcrumbSegment {
  label: string;
  href?: string;
}

export interface BreadcrumbsProps {
  segments: BreadcrumbSegment[];
  maxLabelLength?: number;
}

function truncateLabel(label: string, maxLength: number): { text: string; truncated: boolean } {
  if (label.length <= maxLength) {
    return { text: label, truncated: false };
  }
  return { text: label.slice(0, maxLength) + '…', truncated: true };
}

export const Breadcrumbs: React.FC<BreadcrumbsProps> = ({ segments, maxLabelLength = 30 }) => {
  if (segments.length === 0) return null;

  return (
    <nav className={styles.breadcrumbs} aria-label="Breadcrumb">
      <ol className={styles.list}>
        {segments.map((segment, index) => {
          const isLast = index === segments.length - 1;
          const { text, truncated } = truncateLabel(segment.label, maxLabelLength);

          return (
            <li key={index} className={styles.segment}>
              {index > 0 && <span className={styles.separator} aria-hidden="true">/</span>}
              {isLast || !segment.href ? (
                <span
                  className={styles.current}
                  aria-current={isLast ? 'page' : undefined}
                  title={truncated ? segment.label : undefined}
                >
                  {text}
                </span>
              ) : (
                <Link
                  to={segment.href}
                  className={styles.link}
                  title={truncated ? segment.label : undefined}
                >
                  {text}
                </Link>
              )}
            </li>
          );
        })}
      </ol>
    </nav>
  );
};

export default Breadcrumbs;
