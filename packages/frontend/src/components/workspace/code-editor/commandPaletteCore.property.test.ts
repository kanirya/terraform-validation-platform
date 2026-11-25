// Feature: vscode-grade-editor, Property 12: Command Execution Correctness
// Validates: Requirements 8.4, 8.5
//
// For any Command_Palette selection, the chosen command's action is invoked exactly once and the
// palette closes; for any Escape dismissal, no command action is invoked and the palette closes.
// Exercised over generated command registries with a randomly chosen selection index or dismissal,
// asserting the pure core (`executePaletteEvent` / `PaletteEvent` / `Command`) behaves correctly.

import { describe, it, expect, vi } from 'vitest';
import fc from 'fast-check';
import { executePaletteEvent, type Command, type PaletteEvent } from './commandPaletteCore';

/** Build a registry of `{ id, title, run: vi.fn() }` commands with unique ids. */
function buildRegistry(specs: { id: string; title: string }[]): Command[] {
  return specs.map((s) => ({ id: s.id, title: s.title, run: vi.fn() }));
}

/** Generator for a non-empty command registry with distinct ids. */
const registrySpecArb = fc
  .uniqueArray(
    fc.record({ id: fc.string(), title: fc.string() }),
    { minLength: 1, maxLength: 12, selector: (s) => s.id },
  );

describe('Property 12: Command Execution Correctness', () => {
  it('select invokes exactly the chosen command once, no others, and closes', () => {
    fc.assert(
      fc.property(
        registrySpecArb,
        fc.nat(),
        (specs, rawIndex) => {
          const registry = buildRegistry(specs);
          const chosenIndex = rawIndex % registry.length;
          const chosen = registry[chosenIndex];

          const event: PaletteEvent = { type: 'select', command: chosen };
          const outcome = executePaletteEvent(event);

          // The chosen command's run is invoked exactly once.
          expect(chosen.run).toHaveBeenCalledTimes(1);
          // No other command's run is invoked.
          registry.forEach((command, i) => {
            if (i !== chosenIndex) {
              expect(command.run).not.toHaveBeenCalled();
            }
          });
          // The palette closes.
          expect(outcome.open).toBe(false);
        },
      ),
      { numRuns: 200 },
    );
  });

  it('dismiss invokes no command and closes', () => {
    fc.assert(
      fc.property(registrySpecArb, (specs) => {
        const registry = buildRegistry(specs);

        const event: PaletteEvent = { type: 'dismiss' };
        const outcome = executePaletteEvent(event);

        // No command's run is invoked.
        registry.forEach((command) => expect(command.run).not.toHaveBeenCalled());
        // No command selected, and the palette closes.
        expect(outcome.commandToExecute).toBeNull();
        expect(outcome.open).toBe(false);
      }),
      { numRuns: 200 },
    );
  });
});
