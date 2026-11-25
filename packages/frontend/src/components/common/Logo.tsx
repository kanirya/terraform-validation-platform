import React, { useId } from 'react';
import styles from './Logo.module.css';

/** How the mark animates. */
export type LogoAnimate = 'none' | 'draw' | 'loop' | 'morph';

interface LogoProps {
  /** Rendered width in px (height scales to the mark's aspect ratio). */
  size?: number;
  className?: string;
  /** Accessible label; ignored when `decorative`. */
  title?: string;
  /** When true, the mark is hidden from assistive tech (e.g. inside a labelled loader). */
  decorative?: boolean;
  /**
   * Animation mode:
   *  - `none`  — statically drawn (brand marks, favicon-style use)
   *  - `draw`  — one-shot signature draw-in (hero / login reveal)
   *  - `loop`  — faint outline with a bright gradient tracer (light loading state)
   *  - `morph` — an infrastructure cube assembles then transforms into the TF mark
   *    (the premium loading animation)
   */
  animate?: LogoAnimate;
}

// The mark is drawn in a 132 x 76 box; the TF group is skewed for the italic feel.
const VB_W = 132;
const VB_H = 76;

/** The two letter paths (T, then F), reused across the base, tracer, and morph layers. */
const LETTER_PATHS = [
  'M24 16 H70 M47 16 V64', // T — top bar + stem
  'M92 16 V64 M92 16 H124 M92 38 H116', // F — stem + top bar + middle bar
];

/** Isometric cube wireframe (outer hexagon + inner Y edges), centred in the box. */
const CUBE_PATH =
  'M66 14 L88 26 L88 50 L66 62 L44 50 L44 26 Z M66 38 L66 14 M66 38 L44 50 M66 38 L88 50';

/**
 * The platform brand mark — a bold, outlined italic "TF" monogram. Supports a
 * cinematic `morph` loading mode where a wireframe infrastructure cube draws
 * itself, then dissolves as the gradient TF is drawn in and energized. Original
 * artwork.
 */
export const Logo: React.FC<LogoProps> = ({
  size = 32,
  className,
  title = 'Terraform Platform',
  decorative = false,
  animate = 'none',
}) => {
  const gradientId = `tfGrad-${useId().replace(/:/g, '')}`;
  const a11y = decorative
    ? ({ 'aria-hidden': true } as const)
    : ({ role: 'img', 'aria-label': title } as const);

  const cls = [
    styles.logo,
    animate === 'loop' ? styles.loop : '',
    animate === 'draw' ? styles.draw : '',
    animate === 'morph' ? styles.morph : '',
    className,
  ]
    .filter(Boolean)
    .join(' ');

  const looping = animate === 'loop';
  const morphing = animate === 'morph';
  const needsGradient = looping || morphing;

  return (
    <svg
      width={size}
      height={Math.round((size * VB_H) / VB_W)}
      viewBox={`0 0 ${VB_W} ${VB_H}`}
      fill="none"
      className={cls}
      xmlns="http://www.w3.org/2000/svg"
      {...a11y}
    >
      {!decorative && <title>{title}</title>}
      {needsGradient && (
        <defs>
          <linearGradient id={gradientId} x1="0" y1="0" x2="1" y2="0.35">
            <stop offset="0%" stopColor="#0069ff" />
            <stop offset="50%" stopColor="#33adff" />
            <stop offset="100%" stopColor="#8fd0ff" />
          </linearGradient>
        </defs>
      )}

      {morphing ? (
        <>
          {/* Stage 1: infrastructure cube that assembles then dissolves */}
          <g className={styles.cube} fill="none" strokeWidth={5} strokeLinecap="round" strokeLinejoin="round">
            <path className={styles.cubeStroke} pathLength={1} d={CUBE_PATH} stroke="currentColor" />
          </g>
          {/* Stage 2: the TF mark drawing in with the accent gradient */}
          <g className={styles.tf}>
            <g transform="translate(-6 0) skewX(-9)" fill="none" strokeWidth={11} strokeLinecap="round" strokeLinejoin="round">
              {LETTER_PATHS.map((d, i) => (
                <path key={i} className={styles.tfStroke} pathLength={1} d={d} stroke={`url(#${gradientId})`} />
              ))}
            </g>
          </g>
        </>
      ) : (
        <g transform="skewX(-9)" strokeWidth={11} strokeLinecap="round" strokeLinejoin="round" fill="none">
          {looping ? (
            <>
              {LETTER_PATHS.map((d, i) => (
                <path key={`base-${i}`} className={styles.base} d={d} stroke="currentColor" />
              ))}
              {LETTER_PATHS.map((d, i) => (
                <path
                  key={`tracer-${i}`}
                  className={styles.tracer}
                  pathLength={1}
                  d={d}
                  stroke={`url(#${gradientId})`}
                  style={{ animationDelay: i === 1 ? '0.3s' : '0s' }}
                />
              ))}
            </>
          ) : (
            LETTER_PATHS.map((d, i) => (
              <path key={i} className={styles.stroke} pathLength={1} d={d} stroke="currentColor" />
            ))
          )}
        </g>
      )}
    </svg>
  );
};

export default Logo;
