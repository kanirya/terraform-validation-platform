import React from 'react';
import styles from './Card.module.css';

export interface CardProps {
  children: React.ReactNode;
  className?: string;
  padding?: string;
}

export const Card: React.FC<CardProps> = ({ children, className, padding }) => (
  <div
    className={[styles.card, className].filter(Boolean).join(' ')}
    style={padding ? { padding } : undefined}
  >
    {children}
  </div>
);

export default Card;
