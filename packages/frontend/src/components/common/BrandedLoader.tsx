import React from 'react';
import Logo from './Logo';
import styles from './BrandedLoader.module.css';

interface BrandedLoaderProps {
  /** Cover the whole viewport (initial / auth loads). Otherwise fills its container. */
  fullScreen?: boolean;
  /** Status text under the mark (also the accessible label). */
  label?: string;
  /** Mark width in px. Defaults to a larger size when full-screen. */
  size?: number;
}

/**
 * Branded loading state: the "TF" mark with a bright gradient light tracing its
 * letter paths over a pulsing accent halo, and a shimmering status label.
 * Respects `prefers-reduced-motion`.
 */
export const BrandedLoader: React.FC<BrandedLoaderProps> = ({ fullScreen = false, label = 'Loading', size }) => {
  const markSize = size ?? (fullScreen ? 132 : 96);
  return (
    <div
      className={fullScreen ? styles.overlay : styles.inline}
      role="status"
      aria-live="polite"
      aria-label={label}
    >
      <span className={styles.markWrap}>
        <span className={styles.glow} aria-hidden="true" />
        <Logo animate="morph" decorative size={markSize} className={styles.mark} />
      </span>
      {label ? <span className={styles.label}>{label}</span> : null}
    </div>
  );
};

export default BrandedLoader;
