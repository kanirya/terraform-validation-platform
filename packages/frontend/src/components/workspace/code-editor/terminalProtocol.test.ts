import { describe, it, expect } from 'vitest';
import {
  encodeInputFrame,
  encodeResizeFrame,
  parseServerTextFrame,
  resolveTerminalEndpoint,
} from './terminalProtocol';

// Validates: Requirements 3.1, 3.7 — the frontend Terminal must speak the exact TerminalBridge
// wire protocol (task 10.1): input/resize JSON TEXT frames out, error TEXT frame in.

/**
 * Minimal WebSocket stand-in that records everything sent, so we can assert the exact bytes the
 * Terminal would put on the wire without a real network/DOM.
 */
class MockWebSocket {
  static OPEN = 1;
  readyState = MockWebSocket.OPEN;
  sent: string[] = [];
  send(data: string): void {
    this.sent.push(data);
  }
}

describe('resolveTerminalEndpoint', () => {
  it('derives a ws:// URL from the http REST base origin', () => {
    // Default BASE_URL is http://localhost:5000 → ws://localhost:5000/...
    const url = resolveTerminalEndpoint({ workspaceId: 'ws-123' });
    expect(url).toBe('ws://localhost:5000/api/v1/workspaces/ws-123/terminal');
  });

  it('appends positive integer cols/rows as query params', () => {
    const url = resolveTerminalEndpoint({ workspaceId: 'ws-1', cols: 120, rows: 40 });
    expect(url).toBe('ws://localhost:5000/api/v1/workspaces/ws-1/terminal?cols=120&rows=40');
  });

  it('omits non-positive or fractional cols/rows from the query', () => {
    const url = resolveTerminalEndpoint({ workspaceId: 'ws-1', cols: 0, rows: 24.5 });
    expect(url).toBe('ws://localhost:5000/api/v1/workspaces/ws-1/terminal');
  });

  it('honors an explicit terminalEndpoint override', () => {
    const url = resolveTerminalEndpoint({
      workspaceId: 'ignored',
      terminalEndpoint: 'wss://example.test/term',
      cols: 80,
      rows: 24,
    });
    expect(url).toBe('wss://example.test/term?cols=80&rows=24');
  });

  it('throws when neither endpoint nor workspaceId is provided', () => {
    expect(() => resolveTerminalEndpoint({})).toThrow();
  });
});

describe('encodeInputFrame', () => {
  it('produces an input frame with data forwarded verbatim', () => {
    expect(JSON.parse(encodeInputFrame('ls -la\r'))).toEqual({ type: 'input', data: 'ls -la\r' });
  });

  it('preserves control characters and unicode without alteration', () => {
    const data = '\x03\t héllo\u00e9';
    expect(JSON.parse(encodeInputFrame(data))).toEqual({ type: 'input', data });
  });
});

describe('encodeResizeFrame', () => {
  it('produces a resize frame with the given dimensions', () => {
    expect(JSON.parse(encodeResizeFrame(120, 40))).toEqual({ type: 'resize', cols: 120, rows: 40 });
  });

  it('coerces fractional/zero dimensions to positive integers', () => {
    expect(JSON.parse(encodeResizeFrame(80.9, 0))).toEqual({ type: 'resize', cols: 80, rows: 1 });
  });
});

describe('parseServerTextFrame', () => {
  it('decodes a well-formed error frame', () => {
    expect(parseServerTextFrame('{"type":"error","message":"nope"}')).toEqual({
      type: 'error',
      message: 'nope',
    });
  });

  it('ignores non-error frames and garbled text', () => {
    expect(parseServerTextFrame('{"type":"input","data":"x"}')).toBeNull();
    expect(parseServerTextFrame('not json')).toBeNull();
    expect(parseServerTextFrame('{"type":"error"}')).toBeNull();
  });
});

describe('wire protocol conformance over a mocked WebSocket', () => {
  it('sends exactly the frames the TerminalBridge expects', () => {
    const socket = new MockWebSocket();

    // Simulate the component's onData handler and resize handler sending through the socket.
    if (socket.readyState === MockWebSocket.OPEN) socket.send(encodeInputFrame('echo hi\r'));
    if (socket.readyState === MockWebSocket.OPEN) socket.send(encodeResizeFrame(100, 30));

    expect(socket.sent).toEqual([
      '{"type":"input","data":"echo hi\\r"}',
      '{"type":"resize","cols":100,"rows":30}',
    ]);
  });
});
