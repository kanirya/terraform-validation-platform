/**
 * Pure, framework-free core for the Ctrl+Shift+P Command Palette (task 20.2). The palette is a
 * DISTINCT surface from the Ctrl+P Quick Open overlay (Requirements 8.1, 8.2): Quick Open ranks
 * workspace *files*, whereas the Command Palette ranks and executes editor/workspace *actions*.
 *
 * All logic here is free of React, Radix, and Monaco so it can be unit- and property-tested in
 * isolation (task 20.4 / Property 12). `CommandPalette.tsx` renders the Radix dialog surface on
 * top of this core.
 *
 * Behavior (Requirements 8.3, 8.4, 8.5, 8.6):
 *   - The registry holds a `Command { id, title, run() }` for, at minimum, saving the active
 *     file, formatting the document, toggling the terminal, toggling the problems panel, and
 *     opening settings (Requirement 8.6).
 *   - Queries fuzzy-rank commands by title using the shared `rankFuzzy` helper (Requirement 8.3).
 *   - Selecting a command runs its action exactly once and closes the palette (Requirement 8.4).
 *   - Dismissing (Escape) runs nothing and closes the palette (Requirement 8.5).
 */

import { rankFuzzy, type RankedMatch } from './quickOpen';

/** A single palette action: a stable id, a human-readable title, and a side-effecting runner. */
export interface Command {
  /** Stable identifier for the command (e.g. `file.save`). */
  id: string;
  /** Human-readable title shown in the palette and used as the fuzzy-match key. */
  title: string;
  /** The action to run when the command is selected. Invoked exactly once per selection. */
  run: () => void;
}

/**
 * The set of workspace/editor actions the IDE supplies to the palette. Kept as a flat record of
 * callbacks so `IDE.tsx` can wire its existing handlers (save/format/toggle/open) without the
 * palette knowing anything about the IDE's internals.
 */
export interface CommandPaletteActions {
  /** Save the active editor file (Requirement 8.6). */
  saveActiveFile: () => void;
  /** Format the active document (Requirement 8.6). */
  formatDocument: () => void;
  /** Show/hide the integrated terminal (Requirement 8.6). */
  toggleTerminal: () => void;
  /** Show/hide the problems panel (Requirement 8.6). */
  toggleProblemsPanel: () => void;
  /** Open the editor settings surface (Requirement 8.6). */
  openSettings: () => void;
}

/**
 * Build the default command registry from the IDE-supplied {@link CommandPaletteActions}. The
 * list satisfies the minimum set required by Requirement 8.6; additional commands can be appended
 * by callers.
 */
export function buildCommandRegistry(actions: CommandPaletteActions): Command[] {
  return [
    { id: 'file.save', title: 'File: Save Active File', run: actions.saveActiveFile },
    { id: 'editor.format', title: 'Format Document', run: actions.formatDocument },
    { id: 'view.toggleTerminal', title: 'View: Toggle Terminal', run: actions.toggleTerminal },
    {
      id: 'view.toggleProblems',
      title: 'View: Toggle Problems Panel',
      run: actions.toggleProblemsPanel,
    },
    { id: 'settings.open', title: 'Preferences: Open Settings', run: actions.openSettings },
  ];
}

/**
 * Fuzzy-rank the command registry against `query` by command title, ordered by non-increasing
 * score (Requirement 8.3). Reuses the shared `fzf`-based `rankFuzzy` helper so command ranking
 * and Quick Open file ranking share identical semantics. An empty query returns every command in
 * registry order.
 */
export function rankCommands(commands: readonly Command[], query: string): RankedMatch<Command>[] {
  return rankFuzzy(commands, query, (c) => c.title);
}

/** An interaction with the palette that either selects a command or dismisses the palette. */
export type PaletteEvent =
  | { type: 'select'; command: Command }
  | { type: 'dismiss' };

/** The result of resolving a {@link PaletteEvent}: which command to run, and whether to stay open. */
export interface PaletteOutcome {
  /** The command whose `run()` must be invoked exactly once, or `null` when none should run. */
  commandToExecute: Command | null;
  /** Whether the palette should remain open after this event. Always `false` here. */
  open: boolean;
}

/**
 * Pure resolution of a palette event — no side effects. Selecting yields the chosen command and
 * closes the palette (Requirement 8.4); dismissing yields no command and closes the palette
 * (Requirement 8.5). This function never invokes `run()`, so it is safe to call in tests without
 * triggering effects.
 */
export function resolvePaletteEvent(event: PaletteEvent): PaletteOutcome {
  if (event.type === 'select') {
    return { commandToExecute: event.command, open: false };
  }
  return { commandToExecute: null, open: false };
}

/**
 * Resolve a palette event and perform its single side effect: on `select`, invoke the chosen
 * command's `run()` exactly once; on `dismiss`, invoke nothing (Requirements 8.4, 8.5). Returns
 * the {@link PaletteOutcome} so the caller (the React component) can drive its open state from the
 * same decision the tests assert on (task 20.4 / Property 12).
 */
export function executePaletteEvent(event: PaletteEvent): PaletteOutcome {
  const outcome = resolvePaletteEvent(event);
  if (outcome.commandToExecute) {
    outcome.commandToExecute.run();
  }
  return outcome;
}
