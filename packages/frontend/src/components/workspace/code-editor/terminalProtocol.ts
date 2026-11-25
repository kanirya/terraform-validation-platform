/**
 * Wire protocol helpers for the integrated terminal (`Terminal.tsx`).
 *
 * The frontend `Terminal` connects to the backend `TerminalBridge`
 * (`GET /api/v1/workspaces/{workspaceId}/terminal`, WebSocket, task 10.1). The exact
 * wire protocol — which this module encodes/decodes — is:
 *
 *   client → server: JSON **TEXT** frames only.
 *     - `{"type":"input","data":"<utf8 string>"}` — keystrokes/paste; `data` is forwarded
 *       verbatim to the shell stdin.
 *     - `{"type":"resize","cols":<int>,"rows":<int>}` — terminal resize; positive ints.
 *   server → client: raw shell output as **BINARY** frames, byte-for-byte (write straight to
 *     xterm, decoding UTF-8). Before an early rejection close the server may send a single JSON
 *     TEXT frame `{"type":"error","message":"..."}`.
 *
 * Authentication mirrors the LSP client (`lspClient.ts`): the WebSocket URL is derived from the
 * REST `BASE_URL` with the scheme swapped to `ws`/`wss`, so the same-origin session cookie is
 * carried on the upgrade request. No bearer token is placed on the URL.
 */

import { BASE_URL } from '../../../api/http';

/** A keystroke/paste input frame sent to the shell stdin. */
export interface InputFrame {
  type: 'input';
  data: string;
}

/** A resize control frame carrying the terminal's column/row dimensions. */
export interface ResizeFrame {
  type: 'resize';
  cols: number;
  rows: number;
}

/** An early-rejection error frame the server may send before closing. */
export interface ErrorFrame {
  type: 'error';
  message: string;
}

export interface ResolveTerminalEndpointOptions {
  /** Full WebSocket URL of the terminal bridge, or omit and provide {@link workspaceId}. */
  terminalEndpoint?: string;
  /** Workspace id used to derive the terminal bridge URL when {@link terminalEndpoint} is absent. */
  workspaceId?: string;
  /** Optional initial column count, surfaced as the `?cols=` query param. */
  cols?: number;
  /** Optional initial row count, surfaced as the `?rows=` query param. */
  rows?: number;
}

/**
 * Derive the terminal bridge WebSocket URL. Uses the same backend origin as the REST API
 * (`BASE_URL`), swapping the scheme to `ws`/`wss`, so cookies for that origin are sent on the
 * upgrade request. Optional `cols`/`rows` become query params for the initial PTY size (the
 * emulator still sends an authoritative resize frame once it has measured its container).
 */
export function resolveTerminalEndpoint(options: ResolveTerminalEndpointOptions): string {
  const base = /^https:/i.test(BASE_URL)
    ? BASE_URL.replace(/^https:/i, 'wss:')
    : BASE_URL.replace(/^http:/i, 'ws:');

  let url: string;
  if (options.terminalEndpoint) {
    url = options.terminalEndpoint;
  } else {
    if (!options.workspaceId) {
      throw new Error('resolveTerminalEndpoint requires either terminalEndpoint or workspaceId');
    }
    url = `${base}/api/v1/workspaces/${options.workspaceId}/terminal`;
  }

  const params: string[] = [];
  if (Number.isInteger(options.cols) && (options.cols as number) > 0) {
    params.push(`cols=${options.cols}`);
  }
  if (Number.isInteger(options.rows) && (options.rows as number) > 0) {
    params.push(`rows=${options.rows}`);
  }
  if (params.length === 0) return url;
  return `${url}${url.includes('?') ? '&' : '?'}${params.join('&')}`;
}

/** Encode a keystroke/paste input frame. `data` is forwarded verbatim to the shell stdin. */
export function encodeInputFrame(data: string): string {
  const frame: InputFrame = { type: 'input', data };
  return JSON.stringify(frame);
}

/**
 * Encode a resize control frame. Dimensions are coerced to positive integers so the server
 * always receives valid `cols`/`rows` (guards against fractional/zero values from the fit addon).
 */
export function encodeResizeFrame(cols: number, rows: number): string {
  const frame: ResizeFrame = {
    type: 'resize',
    cols: Math.max(1, Math.floor(cols)),
    rows: Math.max(1, Math.floor(rows)),
  };
  return JSON.stringify(frame);
}

/**
 * Parse a server → client **TEXT** frame. Returns the decoded {@link ErrorFrame} when the frame
 * is a well-formed `{"type":"error","message":"..."}` object, otherwise `null` (unknown/garbled
 * text frames are ignored — real shell output arrives as binary frames).
 */
export function parseServerTextFrame(text: string): ErrorFrame | null {
  try {
    const parsed = JSON.parse(text) as unknown;
    if (
      parsed &&
      typeof parsed === 'object' &&
      (parsed as { type?: unknown }).type === 'error' &&
      typeof (parsed as { message?: unknown }).message === 'string'
    ) {
      return { type: 'error', message: (parsed as ErrorFrame).message };
    }
  } catch {
    /* not JSON — ignore */
  }
  return null;
}
