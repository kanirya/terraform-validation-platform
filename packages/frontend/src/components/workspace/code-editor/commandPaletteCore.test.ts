import { describe, it, expect, vi } from 'vitest';
import {
  buildCommandRegistry,
  rankCommands,
  resolvePaletteEvent,
  executePaletteEvent,
  type Command,
  type CommandPaletteActions,
} from './commandPaletteCore';

function makeActions(): { actions: CommandPaletteActions; spies: Record<keyof CommandPaletteActions, ReturnType<typeof vi.fn>> } {
  const spies = {
    saveActiveFile: vi.fn(),
    formatDocument: vi.fn(),
    toggleTerminal: vi.fn(),
    toggleProblemsPanel: vi.fn(),
    openSettings: vi.fn(),
  };
  return { actions: spies, spies };
}

describe('buildCommandRegistry', () => {
  it('includes the minimum required commands (Requirement 8.6)', () => {
    const { actions } = makeActions();
    const ids = buildCommandRegistry(actions).map((c) => c.id);
    expect(ids).toEqual([
      'file.save',
      'editor.format',
      'view.toggleTerminal',
      'view.toggleProblems',
      'settings.open',
    ]);
  });

  it('wires each command to its action callback', () => {
    const { actions, spies } = makeActions();
    const registry = buildCommandRegistry(actions);
    for (const command of registry) command.run();
    for (const spy of Object.values(spies)) expect(spy).toHaveBeenCalledTimes(1);
  });
});

describe('rankCommands', () => {
  const { actions } = makeActions();
  const registry = buildCommandRegistry(actions);

  it('returns all commands in registry order for an empty query', () => {
    const ranked = rankCommands(registry, '');
    expect(ranked.map((r) => r.item.id)).toEqual(registry.map((c) => c.id));
  });

  it('orders matches by non-increasing score', () => {
    const ranked = rankCommands(registry, 'toggle');
    for (let i = 1; i < ranked.length; i++) {
      expect(ranked[i - 1].score).toBeGreaterThanOrEqual(ranked[i].score);
    }
  });

  it('filters to the fuzzy-matching subset', () => {
    const ranked = rankCommands(registry, 'format');
    expect(ranked.some((r) => r.item.id === 'editor.format')).toBe(true);
  });
});

describe('palette event resolution (Requirements 8.4, 8.5)', () => {
  const command: Command = { id: 'x', title: 'X', run: vi.fn() };

  it('select yields the chosen command and closes without running (pure resolve)', () => {
    const run = vi.fn();
    const outcome = resolvePaletteEvent({ type: 'select', command: { id: 'a', title: 'A', run } });
    expect(outcome.commandToExecute?.id).toBe('a');
    expect(outcome.open).toBe(false);
    expect(run).not.toHaveBeenCalled();
  });

  it('dismiss yields no command and closes', () => {
    const outcome = resolvePaletteEvent({ type: 'dismiss' });
    expect(outcome.commandToExecute).toBeNull();
    expect(outcome.open).toBe(false);
  });

  it('executing a select runs the command exactly once and closes', () => {
    const run = vi.fn();
    const outcome = executePaletteEvent({ type: 'select', command: { id: 'a', title: 'A', run } });
    expect(run).toHaveBeenCalledTimes(1);
    expect(outcome.open).toBe(false);
  });

  it('executing a dismiss runs nothing and closes', () => {
    const run = vi.fn();
    void command;
    const outcome = executePaletteEvent({ type: 'dismiss' });
    expect(run).not.toHaveBeenCalled();
    expect(outcome.commandToExecute).toBeNull();
    expect(outcome.open).toBe(false);
  });
});
