/**
 * Feature: vscode-grade-editor
 * Validates: Requirements 1.2, 1.6, 1.10, 1.11
 *
 * Example tests for the Terraform language-client wiring (lspClient.ts):
 *   - 1.2  A language-client connection is initiated when a workspace / LSP endpoint is provided:
 *          `resolveLspEndpoint` derives the bridge URL and `startTerraformLanguageClient` opens a
 *          WebSocket to it and reports `connecting` -> `connected`.
 *   - 1.10 Static HCL completion providers were removed and completion is delegated to
 *          terraform-ls: the started client uses `documentSelector: ['hcl']`, and MonacoEditor.tsx
 *          registers no `registerCompletionItemProvider` for HCL (guarded against the source).
 *   - 1.11 LSP-unavailable resilience: when the environment can't be prepared, the socket fails to
 *          open, the client fails to start, or the connection drops mid-session, a
 *          `language-server-unavailable` status is reported and a safe (no-op) handle is returned
 *          so editing/saving continue.
 *
 * The heavy runtime deps (monaco-languageclient, vscode-ws-jsonrpc, the codingame vscode-api
 * services, the browser WebSocket) are replaced with lightweight vi.mock stubs so the pure
 * status-transition/URL logic is exercised deterministically without a DOM or real terraform-ls.
 */

import { describe, it, expect, vi, beforeEach } from 'vitest';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

// Shared, mutable control + capture state for the module mocks (hoisted above the vi.mock calls).
const h = vi.hoisted(() => ({
  control: { initServicesShouldFail: false, startShouldFail: false },
  clients: [] as Array<{ config: any; dispose: ReturnType<typeof vi.fn> }>,
}));

vi.mock('../../../api/http', () => ({ BASE_URL: 'http://localhost:5000' }));

vi.mock('@monaco-editor/react', () => ({ loader: { config: vi.fn() } }));

vi.mock('@codingame/monaco-vscode-editor-api', () => ({ default: {} }));

vi.mock('monaco-languageclient/vscode/services', () => ({
  initServices: vi.fn(async () => {
    if (h.control.initServicesShouldFail) throw new Error('services unavailable');
  }),
}));

vi.mock('monaco-languageclient/workerFactory', () => ({ useWorkerFactory: vi.fn() }));

vi.mock('monaco-languageclient', () => ({
  MonacoLanguageClient: class {
    config: any;
    dispose = vi.fn();
    constructor(config: any) {
      this.config = config;
      h.clients.push(this);
    }
    async start() {
      if (h.control.startShouldFail) throw new Error('start failed');
    }
  },
}));

vi.mock('vscode-ws-jsonrpc', () => ({
  WebSocketMessageReader: class {
    constructor(_socket: unknown) {}
  },
  WebSocketMessageWriter: class {
    constructor(_socket: unknown) {}
  },
}));

vi.mock('vscode-languageclient/browser.js', () => ({
  CloseAction: { DoNotRestart: 1, Restart: 2 },
  ErrorAction: { Continue: 1, Shutdown: 2 },
}));

// ---- Fake WebSocket driven manually by the tests ------------------------------------------------

let sockets: FakeWebSocket[] = [];

class FakeWebSocket {
  static readonly CONNECTING = 0;
  static readonly OPEN = 1;
  static readonly CLOSING = 2;
  static readonly CLOSED = 3;

  url: string;
  readyState = FakeWebSocket.CONNECTING;
  onopen: ((this: FakeWebSocket, ev?: unknown) => unknown) | null = null;
  onerror: ((ev?: unknown) => unknown) | null = null;
  onclose: ((ev?: unknown) => unknown) | null = null;
  onmessage: ((ev?: unknown) => unknown) | null = null;
  closeCalls = 0;

  constructor(url: string) {
    this.url = url;
    sockets.push(this);
  }

  send() {}

  close() {
    this.closeCalls += 1;
    this.readyState = FakeWebSocket.CLOSED;
  }
}

vi.setConfig({ testTimeout: 20_000 });

beforeEach(() => {
  vi.resetModules(); // clear the module-level prepareLspEnvironment memo between tests
  vi.clearAllMocks(); // reset call history on the persistent module mocks (e.g. initServices)
  h.control.initServicesShouldFail = false;
  h.control.startShouldFail = false;
  h.clients.length = 0;
  sockets = [];
  (globalThis as unknown as { WebSocket: unknown }).WebSocket = FakeWebSocket;
});

async function load() {
  return import('./lspClient');
}

/** Start a client and wait until the underlying (fake) socket has been constructed. */
async function startAndGetSocket(
  mod: Awaited<ReturnType<typeof load>>,
  opts: Parameters<Awaited<ReturnType<typeof load>>['startTerraformLanguageClient']>[0],
) {
  const p = mod.startTerraformLanguageClient(opts);
  // The first dynamic import of the language client is slow on a busy machine; the default 1s wait
  // made these tests fail intermittently when run alongside other builds.
  await vi.waitFor(() => {
    if (sockets.length === 0) throw new Error('socket not created yet');
  }, { timeout: 10_000, interval: 20 });
  return { p, socket: sockets[0] };
}

const statuses = (onStatus: ReturnType<typeof vi.fn>) => onStatus.mock.calls.map((c) => c[0]);

// -------------------------------------------------------------------------------------------------

describe('resolveLspEndpoint (Requirement 1.2)', () => {
  it('derives the ws bridge URL from a workspace id, reusing the REST origin', async () => {
    const { resolveLspEndpoint } = await load();
    expect(resolveLspEndpoint({ workspaceId: 'ws-1' })).toBe(
      'ws://localhost:5000/api/v1/workspaces/ws-1/lsp',
    );
  });

  it('returns an explicit lspEndpoint unchanged', async () => {
    const { resolveLspEndpoint } = await load();
    expect(
      resolveLspEndpoint({ lspEndpoint: 'wss://example.test/api/v1/workspaces/x/lsp' }),
    ).toBe('wss://example.test/api/v1/workspaces/x/lsp');
  });

  it('throws when neither an endpoint nor a workspace id is provided', async () => {
    const { resolveLspEndpoint } = await load();
    expect(() => resolveLspEndpoint({})).toThrow(/lspEndpoint or workspaceId/);
  });
});

describe('startTerraformLanguageClient connection on mount (Requirements 1.2, 1.10)', () => {
  it('opens a socket to the derived URL and reports connecting -> connected', async () => {
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-9', onStatus });
    expect(socket.url).toBe('ws://localhost:5000/api/v1/workspaces/ws-9/lsp');
    // status is 'connecting' before the socket opens
    expect(statuses(onStatus)).toEqual(['connecting']);

    socket.readyState = FakeWebSocket.OPEN;
    await socket.onopen?.();
    const handle = await p;

    expect(statuses(onStatus)).toEqual(['connecting', 'connected']);
    expect(typeof handle.dispose).toBe('function');
  });

  it('delegates completion to terraform-ls via documentSelector ["hcl"] (Requirement 1.10)', async () => {
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-1', onStatus });
    socket.readyState = FakeWebSocket.OPEN;
    await socket.onopen?.();
    await p;

    expect(h.clients).toHaveLength(1);
    expect(h.clients[0].config.clientOptions.documentSelector).toEqual(['hcl']);
  });

  it('disposing the handle tears down the language client and closes the socket', async () => {
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-1', onStatus });
    socket.readyState = FakeWebSocket.OPEN;
    await socket.onopen?.();
    const handle = await p;

    handle.dispose();
    expect(h.clients[0].dispose).toHaveBeenCalledTimes(1);
    expect(socket.closeCalls).toBeGreaterThanOrEqual(1);
    // idempotent
    expect(() => handle.dispose()).not.toThrow();
    expect(h.clients[0].dispose).toHaveBeenCalledTimes(1);
  });
});

describe('LSP-unavailable resilience (Requirement 1.11)', () => {
  it('reports unavailable and returns a no-op handle (no socket) when the environment cannot be prepared', async () => {
    h.control.initServicesShouldFail = true;
    const mod = await load();
    const onStatus = vi.fn();

    const handle = await mod.startTerraformLanguageClient({ workspaceId: 'ws-1', onStatus });

    expect(onStatus).toHaveBeenCalledWith('language-server-unavailable');
    expect(sockets).toHaveLength(0);
    expect(() => handle.dispose()).not.toThrow();
  });

  it('reports unavailable when the socket errors before opening', async () => {
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-1', onStatus });
    socket.onerror?.({});
    await p;

    expect(onStatus).toHaveBeenLastCalledWith('language-server-unavailable');
    expect(h.clients).toHaveLength(0);
  });

  it('reports unavailable when the socket closes before opening', async () => {
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-1', onStatus });
    socket.onclose?.({ code: 1006, reason: '' });
    await p;

    expect(onStatus).toHaveBeenLastCalledWith('language-server-unavailable');
  });

  it('reports unavailable and disposes the client when the client fails to start', async () => {
    h.control.startShouldFail = true;
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-1', onStatus });
    socket.readyState = FakeWebSocket.OPEN;
    await socket.onopen?.();
    const handle = await p;

    expect(onStatus).toHaveBeenLastCalledWith('language-server-unavailable');
    expect(h.clients[0].dispose).toHaveBeenCalled();
    // a safe handle is still returned so the caller isn't left hanging (editing/saving continue)
    expect(() => handle.dispose()).not.toThrow();
  });

  it('reports unavailable when a live connection drops mid-session', async () => {
    const mod = await load();
    const onStatus = vi.fn();

    const { p, socket } = await startAndGetSocket(mod, { workspaceId: 'ws-1', onStatus });
    socket.readyState = FakeWebSocket.OPEN;
    await socket.onopen?.();
    await p;
    expect(statuses(onStatus)).toEqual(['connecting', 'connected']);

    // Connection drops after a successful start.
    socket.readyState = FakeWebSocket.OPEN;
    socket.onclose?.({ code: 1006, reason: 'dropped' });

    expect(onStatus).toHaveBeenLastCalledWith('language-server-unavailable');
    expect(h.clients[0].dispose).toHaveBeenCalled();
  });
});

describe('prepareLspEnvironment (Requirements 1.2, 1.11)', () => {
  it('prepares the shared monaco/vscode environment once and memoizes success', async () => {
    const mod = await load();
    const services = await import('monaco-languageclient/vscode/services');

    await expect(mod.prepareLspEnvironment()).resolves.toBe(true);
    await expect(mod.prepareLspEnvironment()).resolves.toBe(true);

    expect(services.initServices).toHaveBeenCalledTimes(1);
  });

  it('resolves false when vscode services fail to initialize', async () => {
    h.control.initServicesShouldFail = true;
    const mod = await load();
    await expect(mod.prepareLspEnvironment()).resolves.toBe(false);
  });
});

describe('static HCL completion providers removed (Requirement 1.10)', () => {
  // Closest verifiable seam without a real monaco: MonacoEditor.tsx must not register a static
  // HCL completion provider (completion is delegated to terraform-ls via the language client).
  const editorSource = readFileSync(
    fileURLToPath(new URL('./MonacoEditor.tsx', import.meta.url)),
    'utf8',
  );

  it('MonacoEditor.tsx registers no monaco completion item provider', () => {
    expect(editorSource).not.toMatch(/registerCompletionItemProvider/);
  });

  it('MonacoEditor.tsx documents that completion is delegated to terraform-ls', () => {
    expect(editorSource).toMatch(/terraform-ls/);
  });
});
