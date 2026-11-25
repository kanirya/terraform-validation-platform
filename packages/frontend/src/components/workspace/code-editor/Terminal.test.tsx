// @vitest-environment jsdom
//
// Feature: vscode-grade-editor
// Validates: Requirements 3.1, 3.7
//
// Example tests for the integrated terminal (task 17.2). These cover the two observable
// behaviors of `Terminal.tsx`:
//   - 3.1  The integrated terminal renders (xterm.js) — the component mounts a container and
//          opens an xterm emulator into it.
//   - 3.7  On fit/resize the frontend sends the updated {cols, rows} dimensions to the backend
//          over the terminal protocol as a `{type:"resize",cols,rows}` frame.
//
// xterm.js and its addons are mocked (they require a real canvas/DOM the jsdom environment does
// not provide), and the global WebSocket + ResizeObserver are stubbed so the render → wire path
// is exercised deterministically. The exact resize-frame *encoding* is additionally covered by
// the pure protocol seam in `terminalProtocol.test.ts`; here we assert the render + the
// fit→resize→send wiring that produces that frame.

import React from 'react';
import { describe, it, expect, beforeEach, afterEach, vi } from 'vitest';
import { render, cleanup, act } from '@testing-library/react';

// --- Shared state captured from the mocked modules --------------------------------------------
const hoisted = vi.hoisted(() => {
  const state: {
    term: any;
    fitAddon: any;
    socket: any;
  } = { term: null, fitAddon: null, socket: null };
  return { state };
});

// Mock xterm: record the created terminal, capture the onData/onResize callbacks, and remember
// which element `open()` mounted into (that is the "render" assertion for 3.1).
vi.mock('xterm', () => {
  class Terminal {
    cols = 80;
    rows = 24;
    openedInto: HTMLElement | null = null;
    onDataCb: ((data: string) => void) | null = null;
    onResizeCb: (() => void) | null = null;
    constructor() {
      hoisted.state.term = this;
    }
    loadAddon() {}
    open(el: HTMLElement) {
      this.openedInto = el;
    }
    onData(cb: (data: string) => void) {
      this.onDataCb = cb;
      return { dispose() {} };
    }
    onResize(cb: () => void) {
      this.onResizeCb = cb;
      return { dispose() {} };
    }
    write() {}
    dispose() {}
  }
  return { Terminal };
});

// The fit addon's `fit()` re-measures the container; in real xterm this fires `onResize`. The mock
// reproduces that link so a fit propagates into the component's resize→send path.
vi.mock('xterm-addon-fit', () => {
  class FitAddon {
    constructor() {
      hoisted.state.fitAddon = this;
    }
    fit() {
      hoisted.state.term?.onResizeCb?.();
    }
    dispose() {}
  }
  return { FitAddon };
});

vi.mock('xterm-addon-web-links', () => {
  class WebLinksAddon {
    dispose() {}
  }
  return { WebLinksAddon };
});

// The CSS import has no behavior under test.
vi.mock('xterm/css/xterm.css', () => ({}));

// --- Global stubs (WebSocket + ResizeObserver) ------------------------------------------------
class MockWebSocket {
  static CONNECTING = 0;
  static OPEN = 1;
  static CLOSING = 2;
  static CLOSED = 3;
  url: string;
  binaryType = '';
  readyState = MockWebSocket.CONNECTING;
  sent: string[] = [];
  onopen: (() => void) | null = null;
  onmessage: ((e: MessageEvent) => void) | null = null;
  onerror: (() => void) | null = null;
  onclose: (() => void) | null = null;
  constructor(url: string) {
    this.url = url;
    hoisted.state.socket = this;
  }
  send(data: string) {
    this.sent.push(data);
  }
  close() {
    this.readyState = MockWebSocket.CLOSED;
  }
}

class MockResizeObserver {
  observe() {}
  unobserve() {}
  disconnect() {}
}

// Import after mocks are registered.
import Terminal from './Terminal';

/** Parse the resize frames the component sent over the socket. */
function resizeFramesSent(): Array<{ cols: number; rows: number }> {
  const socket = hoisted.state.socket as MockWebSocket;
  return socket.sent
    .map((raw) => {
      try {
        return JSON.parse(raw) as { type: string; cols?: number; rows?: number };
      } catch {
        return null;
      }
    })
    .filter((f): f is { type: string; cols: number; rows: number } => !!f && f.type === 'resize')
    .map((f) => ({ cols: f.cols, rows: f.rows }));
}

describe('Terminal', () => {
  beforeEach(() => {
    hoisted.state.term = null;
    hoisted.state.fitAddon = null;
    hoisted.state.socket = null;
    vi.stubGlobal('WebSocket', MockWebSocket as unknown as typeof WebSocket);
    vi.stubGlobal('ResizeObserver', MockResizeObserver as unknown as typeof ResizeObserver);
  });

  afterEach(() => {
    cleanup();
    vi.unstubAllGlobals();
  });

  // 3.1 — the integrated terminal renders (xterm.js).
  it('renders a terminal container and opens an xterm emulator into it', () => {
    const { getByTestId } = render(<Terminal workspaceId="ws-1" />);

    const container = getByTestId('integrated-terminal');
    expect(container).toBeTruthy();

    // xterm was constructed and mounted into the rendered container element (3.1).
    expect(hoisted.state.term).not.toBeNull();
    expect(hoisted.state.term.openedInto).toBe(container);

    // A WebSocket to the TerminalBridge was opened for this workspace.
    expect(hoisted.state.socket.url).toBe(
      'ws://localhost:5000/api/v1/workspaces/ws-1/terminal?cols=80&rows=24',
    );
  });

  // 3.7 — on connect the component sends an authoritative initial size to the backend.
  it('sends the current {cols, rows} dimensions once the socket opens', () => {
    render(<Terminal workspaceId="ws-1" />);
    const socket = hoisted.state.socket as MockWebSocket;

    act(() => {
      socket.readyState = MockWebSocket.OPEN;
      socket.onopen?.();
    });

    const frames = resizeFramesSent();
    expect(frames.length).toBeGreaterThan(0);
    // The default xterm dimensions (80x24) are relayed as a resize frame.
    expect(frames).toContainEqual({ cols: 80, rows: 24 });
  });

  // 3.7 — a fit/resize after the terminal's dimensions change sends the *updated* dimensions.
  it('sends the updated dimensions to the backend on resize', () => {
    render(<Terminal workspaceId="ws-1" />);
    const socket = hoisted.state.socket as MockWebSocket;

    act(() => {
      socket.readyState = MockWebSocket.OPEN;
      socket.onopen?.();
    });

    // Simulate the container growing: xterm re-measures to a new size, then a fit fires onResize.
    hoisted.state.term.cols = 120;
    hoisted.state.term.rows = 40;
    act(() => {
      hoisted.state.term.onResizeCb?.();
    });

    const frames = resizeFramesSent();
    expect(frames).toContainEqual({ cols: 120, rows: 40 });
  });

  // 3.7 — resize frames are not sent while the socket is not open (guards against wire errors).
  it('does not send a resize frame while the socket is still connecting', () => {
    render(<Terminal workspaceId="ws-1" />);
    const socket = hoisted.state.socket as MockWebSocket;
    expect(socket.readyState).toBe(MockWebSocket.CONNECTING);

    act(() => {
      hoisted.state.term.onResizeCb?.();
    });

    expect(resizeFramesSent()).toHaveLength(0);
  });
});
