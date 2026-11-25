import React, { useEffect, useMemo, useRef, useState } from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import {
  type Command,
  rankCommands,
  executePaletteEvent,
} from './commandPaletteCore';
import styles from './CommandPalette.module.css';

// ---------------------------------------------------------------------------
// CommandPalette
//
// A DISTINCT Ctrl+Shift+P surface from the Ctrl+P Quick Open overlay
// (Requirements 8.1, 8.2), built on `@radix-ui/react-dialog` so it inherits
// focus trapping, focus restore, ARIA dialog semantics, and Escape-to-close.
//
// Behavior (Requirements 8.3, 8.4, 8.5, 8.6):
//   - Fuzzy-ranks the injected command registry by title via the shared
//     `rankCommands`/`rankFuzzy` helper (8.3); an empty query lists all
//     commands in registry order.
//   - Selecting a command (Enter or click) runs its action exactly once and
//     closes the palette (8.4) — routed through the pure `executePaletteEvent`
//     core so task 20.4's property test can assert the same decision.
//   - Escape closes the palette without executing anything (8.5); this is
//     handled by Radix's dialog dismissal, which never runs a command.
//   - The command registry (save / format / toggle terminal / toggle problems
//     / open settings) is supplied by the caller (see `buildCommandRegistry`).
// ---------------------------------------------------------------------------

export interface CommandPaletteProps {
  /** Whether the palette is open. */
  open: boolean;
  /** Called to change open state (Radix drives this on Escape / outside click). */
  onOpenChange: (open: boolean) => void;
  /** The command registry to search and execute. */
  commands: readonly Command[];
}

const CommandPalette: React.FC<CommandPaletteProps> = ({ open, onOpenChange, commands }) => {
  const [query, setQuery] = useState('');
  const [activeIndex, setActiveIndex] = useState(0);
  const inputRef = useRef<HTMLInputElement>(null);

  // Reset the query and selection each time the palette is opened.
  useEffect(() => {
    if (open) {
      setQuery('');
      setActiveIndex(0);
    }
  }, [open]);

  const ranked = useMemo(() => rankCommands(commands, query), [commands, query]);

  // Keep the active index within the current result bounds as the query changes.
  useEffect(() => {
    setActiveIndex((i) => (ranked.length === 0 ? 0 : Math.min(i, ranked.length - 1)));
  }, [ranked.length]);

  // Run a command exactly once and close the palette (Requirement 8.4). The pure
  // `executePaletteEvent` core performs the single `run()` invocation.
  const selectCommand = (command: Command) => {
    executePaletteEvent({ type: 'select', command });
    onOpenChange(false);
  };

  const handleInputKeyDown = (e: React.KeyboardEvent<HTMLInputElement>) => {
    if (e.key === 'ArrowDown') {
      e.preventDefault();
      setActiveIndex((i) => (ranked.length === 0 ? 0 : (i + 1) % ranked.length));
    } else if (e.key === 'ArrowUp') {
      e.preventDefault();
      setActiveIndex((i) => (ranked.length === 0 ? 0 : (i - 1 + ranked.length) % ranked.length));
    } else if (e.key === 'Enter') {
      e.preventDefault();
      const match = ranked[activeIndex];
      if (match) selectCommand(match.item);
    }
    // Escape is intentionally left to Radix's Dialog, which closes the palette
    // without executing any command (Requirement 8.5).
  };

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Portal>
        <Dialog.Overlay className={styles.overlay} />
        <Dialog.Content
          className={styles.palette}
          aria-label="Command Palette"
          onOpenAutoFocus={(e) => {
            // Focus the query input rather than the first result.
            e.preventDefault();
            inputRef.current?.focus();
          }}
        >
          <Dialog.Title className={styles.srOnly}>Command Palette</Dialog.Title>
          <input
            ref={inputRef}
            className={styles.input}
            type="text"
            placeholder="Type a command name..."
            aria-label="Command palette query"
            value={query}
            onChange={(e) => {
              setQuery(e.target.value);
              setActiveIndex(0);
            }}
            onKeyDown={handleInputKeyDown}
          />
          <div className={styles.results} role="listbox" aria-label="Commands">
            {ranked.length === 0 ? (
              <div className={styles.empty}>No matching commands.</div>
            ) : (
              ranked.map((r, i) => (
                <div
                  key={r.item.id}
                  role="option"
                  aria-selected={i === activeIndex}
                  className={`${styles.item} ${i === activeIndex ? styles.itemActive : ''}`}
                  onMouseEnter={() => setActiveIndex(i)}
                  onClick={() => selectCommand(r.item)}
                >
                  <span>{r.item.title}</span>
                  <span className={styles.itemId}>{r.item.id}</span>
                </div>
              ))
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
};

export default CommandPalette;
