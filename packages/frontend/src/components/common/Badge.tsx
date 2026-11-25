import React from 'react';
import styles from './Badge.module.css';

export interface BadgeProps {
  color: string;
  backgroundColor?: string;
  size?: 'sm' | 'md';
  children: React.ReactNode;
  className?: string;
}

export const Badge: React.FC<BadgeProps> = ({
  color,
  backgroundColor,
  size = 'md',
  children,
  className,
}) => {
  const bg = backgroundColor ?? `${color}1f`;

  return (
    <span
      className={[styles.badge, styles[size], className].filter(Boolean).join(' ')}
      style={{ color, backgroundColor: bg }}
    >
      {children}
    </span>
  );
};

export default Badge;
