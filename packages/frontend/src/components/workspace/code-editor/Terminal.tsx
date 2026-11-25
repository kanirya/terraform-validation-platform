/**
 * Integrated terminal (`xterm.js`) wired to the backend `TerminalBridge` WebSocket.
 *
 * Requirements:
 *   - 3.1 — render a Terminal using `xterm.js` within the IDE.
 *   - 3.7 — send the updated column/row dimensions to the PTY on resize.
 *
 * Design (task 17.1): renders an `xterm.js` {@link XTerminal} with the fit addon
 * (`xterm-addon-fit`) and web-links addon (`xterm-addon-web-links`), connects a WebSocket to the
 * `TerminalBridge` (`GET /api/v1/workspaces/{workspaceId}/terminal`), and streams input/output:
 *   - `term.onData` → `{"type":"input","data":...}` TEXT frame (keystrokes/paste).
 *   - BINARY frame from server → `term.write(bytes)` (raw shell output, UTF-8 decoded by xterm).
 *   - `{"type":"error","message":...}` TEXT frame → written to the terminal.
 *   - fit-on-mount + `ResizeObserver` → `{"type":"resize","cols":...,"rows":...}` control frames.
 *
 * Authentication is cookie-based (same-origin session cookie carried on the WS upgrade), matching
 * `lspClient.ts`; no token is placed on the URL. Connection failures are surfaced inside the
 * terminal itself so the component degrades gracefully. This is a self-contained component keyed
 * off a `workspaceId` prop; IDE wiring is task 25.1.
 */

import React, { useEffect, useRef } from 'react';
import { Terminal as XTerminal } from 'xterm';
import { FitAddon } from 'xterm-addon-fit';
import { WebLinksAddon } from 'xterm-addon-web-links';
import 'xterm/css/xterm.css';
import styles from './Terminal.module.css';
import {
  encodeInputFrame,
  encodeResizeFrame,
  parseServerTextFrame,
  resolveTerminalEndpoint,
} from './terminalProtocol';

interface TerminalProps {
  /** Workspace id used to derive the terminal bridge URL. */
  workspaceId: string;
  /** Full WebSocket URL of the terminal bridge; overrides {@link workspaceId} derivation. */
  terminalEndpoint?: string;
  /** Optional extra class applied to the terminal container. */
  className?: string;
}

/** Default xterm theme tuned for the IDE's dark surfaces. */
const TERMINAL_THEME = {
  background: '#1e1e1e',
  foreground: '#d4d4d4',
  cursor: '#d4d4d4',
} as const;

const Terminal: React.FC<TerminalProps> = ({ workspaceId, terminalEndpoint, className }) => {
  const containerRef = useRef<HTMLDivElement | null>(null);

  useEffect(() => {
    const container = containerRef.current;
    if (!container) return;

    let disposed = false;

    // --- xterm emulator + addons -------------------------------------------------
    const term = new XTerminal({
      convertEol: false,
      cursorBlink: true,
      fontFamily: 'Menlo, Monaco, "Cascadia Code", "Courier New", monospace',
      fontSize: 13,
      theme: TERMINAL_THEME,
    });
    const fitAddon = new FitAddon();
    const webLinksAddon = new WebLinksAddon();
    term.loadAddon(fitAddon);
    term.loadAddon(webLinksAddon);
    term.open(container);

    const safeFit = () => {
      try {
        fitAddon.fit();
      } catch {
        /* container not measurable yet — ignored */
      }
    };
    safeFit();

    // --- WebSocket to the TerminalBridge -----------------------------------------
    const url = resolveTerminalEndpoint({
      workspaceId,
      terminalEndpoint,
      cols: term.cols,
      rows: term.rows,
    });
    const socket = new WebSocket(url);
    socket.binaryType = 'arraybuffer';

    let opened = false;

    const sendResize = () => {
      if (socket.readyState === WebSocket.OPEN) {
        socket.send(encodeResizeFrame(term.cols, term.rows));
      }
    };

    // Keystrokes / paste → input frames (verbatim data to shell stdin).
    const dataSub = term.onData((data) => {
      if (socket.readyState === WebSocket.OPEN) {
        socket.send(encodeInputFrame(data));
      }
    });

    // xterm fires onResize whenever cols/rows change (e.g. via fitAddon.fit()); relay to the PTY.
    const resizeSub = term.onResize(() => {
      sendResize();
    });

    // Re-fit when the container's box changes; fit() → onResize → sendResize().
    const resizeObserver = new ResizeObserver(() => {
      safeFit();
    });
    resizeObserver.observe(container);

    socket.onopen = () => {
      opened = true;
      // Re-measure now that the socket is live, then send an authoritative initial size.
      safeFit();
      sendResize();
    };

    socket.onmessage = (event: MessageEvent) => {
      const data = event.data;
      if (data instanceof ArrayBuffer) {
        // Raw shell output: hand the bytes to xterm, which decodes UTF-8 (handling multibyte
        // sequences split across frames).
        term.write(new Uint8Array(data));
        return;
      }
      if (typeof data === 'string') {
        const errorFrame = parseServerTextFrame(data);
        if (errorFrame) {
          term.write(`\r\n\x1b[31m${errorFrame.message}\x1b[0m\r\n`);
        }
        return;
      }
      // Fallback for environments delivering Blob binary frames.
      if (typeof Blob !== 'undefined' && data instanceof Blob) {
        data.arrayBuffer().then((buf) => {
          if (!disposed) term.write(new Uint8Array(buf));
        });
      }
    };

    socket.onerror = () => {
      if (!opened) {
        term.write('\r\n\x1b[31mUnable to connect to the terminal session.\x1b[0m\r\n');
      }
    };

    socket.onclose = () => {
      if (!disposed) {
        term.write('\r\n\x1b[33m[terminal session closed]\x1b[0m\r\n');
      }
    };

    // --- Cleanup on unmount / workspace change -----------------------------------
    return () => {
      disposed = true;
      resizeObserver.disconnect();
      dataSub.dispose();
      resizeSub.dispose();
      try {
        if (
          socket.readyState === WebSocket.OPEN ||
          socket.readyState === WebSocket.CONNECTING
        ) {
          socket.close();
        }
      } catch {
        /* best-effort */
      }
      fitAddon.dispose();
      webLinksAddon.dispose();
      term.dispose();
    };
  }, [workspaceId, terminalEndpoint]);

  return (
    <div
      ref={containerRef}
      className={className ? `${styles.terminal} ${className}` : styles.terminal}
      data-testid="integrated-terminal"
    />
  );
};

export default Terminal;
