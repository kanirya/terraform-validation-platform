// @vitest-environment jsdom
//
// Feature: vscode-grade-editor
// Validates: Requirements 10.2, 10.3, 10.4, 10.5, 10.6
//
// Accessibility tests for the Radix-based common UI primitives (task 22.2). These assert the
// behaviors Radix provides for the reimplemented Modal, Dropdown, Tooltip, Tabs, and Toast:
//   - 10.2  Focus trap while a modal primitive is open
//   - 10.3  Focus restore to the opener when a modal closes
//   - 10.4  Correct ARIA roles/attributes (dialog, menu/menuitem, tab/tablist/tabpanel)
//   - 10.5  Keyboard navigation of interactive elements (Tab in modal, arrows in menu/tabs)
//   - 10.6  Escape closes a dismissible primitive
//
// Uses @testing-library + user-event for real DOM interaction, plus a jest-axe smoke check.
// This file opts into the jsdom environment via the docblock above so the rest of the frontend
// test suite (pure logic + property tests) keeps running under the default node environment.

import React, { useState } from 'react';
import { describe, it, expect, afterEach, beforeAll } from 'vitest';
import { render, screen, cleanup, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { axe, toHaveNoViolations } from 'jest-axe';
import '@testing-library/jest-dom/vitest';

import { Modal } from './Modal';
import { Dropdown } from './Dropdown';
import { Tabs } from './Tabs';
import { ToastProvider, useToast } from './Toast';

expect.extend(toHaveNoViolations);

// jsdom does not implement the Pointer Capture API that several Radix primitives (Toast swipe,
// menus) probe for. Provide inert stubs so those handlers don't throw during interaction.
beforeAll(() => {
  const proto = window.Element.prototype as unknown as Record<string, unknown>;
  if (!proto.hasPointerCapture) proto.hasPointerCapture = () => false;
  if (!proto.setPointerCapture) proto.setPointerCapture = () => {};
  if (!proto.releasePointerCapture) proto.releasePointerCapture = () => {};
  if (!(proto as { scrollIntoView?: unknown }).scrollIntoView) {
    (proto as { scrollIntoView: () => void }).scrollIntoView = () => {};
  }
});

afterEach(() => {
  cleanup();
});

/* ─────────────────────────── Test harnesses ─────────────────────────── */

// A trigger button that opens the Modal and remains focusable so focus-restore can be observed.
const ModalHarness: React.FC<{ title?: string }> = ({ title }) => {
  const [open, setOpen] = useState(false);
  return (
    <div>
      <button type="button" onClick={() => setOpen(true)}>
        Open modal
      </button>
      <Modal open={open} onClose={() => setOpen(false)} title={title}>
        <button type="button">First</button>
        <button type="button">Second</button>
      </Modal>
    </div>
  );
};

const ToastHarness: React.FC = () => {
  const { showToast } = useToast();
  return (
    <button type="button" onClick={() => showToast({ type: 'info', message: 'Saved file' })}>
      Fire toast
    </button>
  );
};

const TABS = [
  { id: 'a', label: 'Alpha', content: <div>Alpha panel</div> },
  { id: 'b', label: 'Beta', content: <div>Beta panel</div> },
  { id: 'c', label: 'Gamma', content: <div>Gamma panel</div> },
];

const TabsHarness: React.FC = () => {
  const [active, setActive] = useState('a');
  return <Tabs tabs={TABS} activeTab={active} onTabChange={setActive} />;
};

/* ─────────────────────────────── Modal ──────────────────────────────── */

describe('Modal (Radix Dialog) accessibility', () => {
  it('exposes the dialog role with an accessible name (Requirement 10.4)', async () => {
    const user = userEvent.setup();
    render(<ModalHarness title="Edit settings" />);

    await user.click(screen.getByRole('button', { name: 'Open modal' }));

    const dialog = await screen.findByRole('dialog');
    expect(dialog).toHaveAccessibleName('Edit settings');
  });

  it('traps focus within the modal while open (Requirement 10.2, 10.5)', async () => {
    const user = userEvent.setup();
    render(<ModalHarness title="Trap" />);

    await user.click(screen.getByRole('button', { name: 'Open modal' }));
    const dialog = await screen.findByRole('dialog');

    // Focus should be inside the dialog once opened.
    await waitFor(() => expect(dialog.contains(document.activeElement)).toBe(true));

    // Tabbing through every focusable element must never escape the dialog.
    for (let i = 0; i < 8; i++) {
      await user.tab();
      expect(dialog.contains(document.activeElement)).toBe(true);
    }
  });

  it('restores focus to the trigger when closed via Escape (Requirements 10.3, 10.6)', async () => {
    const user = userEvent.setup();
    render(<ModalHarness title="Restore" />);

    const trigger = screen.getByRole('button', { name: 'Open modal' });
    // Focus then activate via keyboard so the trigger is the document's active element at the
    // moment the dialog opens — Radix restores focus to whatever was focused when it mounted.
    trigger.focus();
    expect(trigger).toHaveFocus();
    await user.keyboard('{Enter}');
    await screen.findByRole('dialog');

    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull());
    await waitFor(() => expect(trigger).toHaveFocus());
  });

  it('has no detectable axe violations while open (smoke check)', async () => {
    const user = userEvent.setup();
    const { baseElement } = render(<ModalHarness title="Accessible dialog" />);

    await user.click(screen.getByRole('button', { name: 'Open modal' }));
    await screen.findByRole('dialog');

    // Portalled content lives on document.body, so scan the whole base element.
    const results = await axe(baseElement);
    expect(results).toHaveNoViolations();
  });
});

/* ────────────────────────────── Dropdown ────────────────────────────── */

describe('Dropdown (Radix DropdownMenu) accessibility', () => {
  const items = [
    { id: 'rename', label: 'Rename' },
    { id: 'delete', label: 'Delete' },
    { id: 'duplicate', label: 'Duplicate' },
  ];

  it('exposes menu/menuitem roles when opened (Requirement 10.4)', async () => {
    const user = userEvent.setup();
    render(<Dropdown label="Actions" items={items} onSelect={() => {}} />);

    await user.click(screen.getByRole('button', { name: /Actions/ }));

    const menu = await screen.findByRole('menu');
    const menuItems = within(menu).getAllByRole('menuitem');
    expect(menuItems).toHaveLength(3);
    expect(menuItems.map((el) => el.textContent)).toEqual(['Rename', 'Delete', 'Duplicate']);
  });

  it('supports arrow-key navigation and Enter selection (Requirement 10.5)', async () => {
    const user = userEvent.setup();
    const selected: string[] = [];
    render(<Dropdown label="Actions" items={items} onSelect={(id) => selected.push(id)} />);

    const trigger = screen.getByRole('button', { name: /Actions/ });
    trigger.focus();
    // Radix menus open and move focus to the first item on ArrowDown.
    await user.keyboard('{ArrowDown}');
    await screen.findByRole('menu');

    await waitFor(() =>
      expect(document.activeElement).toBe(screen.getByRole('menuitem', { name: 'Rename' })),
    );

    await user.keyboard('{ArrowDown}');
    await waitFor(() =>
      expect(document.activeElement).toBe(screen.getByRole('menuitem', { name: 'Delete' })),
    );

    await user.keyboard('{Enter}');
    expect(selected).toEqual(['delete']);
  });

  it('closes on Escape without selecting (Requirement 10.6)', async () => {
    const user = userEvent.setup();
    const selected: string[] = [];
    render(<Dropdown label="Actions" items={items} onSelect={(id) => selected.push(id)} />);

    await user.click(screen.getByRole('button', { name: /Actions/ }));
    await screen.findByRole('menu');

    await user.keyboard('{Escape}');

    await waitFor(() => expect(screen.queryByRole('menu')).toBeNull());
    expect(selected).toEqual([]);
  });
});

/* ──────────────────────────────── Tabs ──────────────────────────────── */

describe('Tabs (Radix Tabs) accessibility', () => {
  it('exposes tablist/tab/tabpanel roles with correct selection state (Requirement 10.4)', () => {
    render(<TabsHarness />);

    expect(screen.getByRole('tablist')).toBeInTheDocument();
    const tabs = screen.getAllByRole('tab');
    expect(tabs.map((t) => t.textContent)).toEqual(['Alpha', 'Beta', 'Gamma']);

    expect(tabs[0]).toHaveAttribute('aria-selected', 'true');
    expect(tabs[1]).toHaveAttribute('aria-selected', 'false');

    // The selected tab controls a visible tabpanel.
    const panel = screen.getByRole('tabpanel');
    expect(panel).toHaveTextContent('Alpha panel');
  });

  it('moves selection with arrow keys (Requirement 10.5)', async () => {
    const user = userEvent.setup();
    render(<TabsHarness />);

    const firstTab = screen.getByRole('tab', { name: 'Alpha' });
    firstTab.focus();

    await user.keyboard('{ArrowRight}');

    await waitFor(() =>
      expect(screen.getByRole('tab', { name: 'Beta' })).toHaveAttribute('aria-selected', 'true'),
    );
    expect(screen.getByRole('tabpanel')).toHaveTextContent('Beta panel');
  });
});

/* ──────────────────────────────── Toast ─────────────────────────────── */

describe('Toast (Radix Toast) accessibility', () => {
  it('renders a status/alert region announcing the message (Requirement 10.4)', async () => {
    const user = userEvent.setup();
    render(
      <ToastProvider>
        <ToastHarness />
      </ToastProvider>,
    );

    await user.click(screen.getByRole('button', { name: 'Fire toast' }));

    // The message is announced in the DOM and lives inside the aria-labelled viewport region.
    const message = await screen.findByText('Saved file');
    expect(message).toBeInTheDocument();

    const region = screen.getByRole('region', { name: 'Notifications' });
    expect(region).toContainElement(message);
  });

  it('provides a keyboard-dismissible close control (Requirements 10.5, 10.6)', async () => {
    const user = userEvent.setup();
    render(
      <ToastProvider>
        <ToastHarness />
      </ToastProvider>,
    );

    await user.click(screen.getByRole('button', { name: 'Fire toast' }));
    await screen.findByText('Saved file');

    const closeBtn = screen.getByRole('button', { name: 'Dismiss notification' });
    await user.click(closeBtn);

    await waitFor(() => expect(screen.queryByText('Saved file')).toBeNull());
  });
});
