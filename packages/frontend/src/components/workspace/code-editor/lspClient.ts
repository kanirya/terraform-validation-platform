/**
 * Terraform Language Server (LSP) client wiring for the Monaco editor.
 *
 * This module connects the in-browser Monaco editor to the backend `LspBridge`
 * WebSocket (`GET /api/v1/workspaces/{id}/lsp`), which relays LSP JSON-RPC to a
 * per-workspace `terraform-ls` process. Language intelligence (completion, hover,
 * go-to-definition, document symbols, formatting, and diagnostics) is delegated to
 * `terraform-ls` instead of the previous hand-maintained static lists.
 *
 * Integration approach (monaco-languageclient 9.x):
 *   - `monaco-languageclient@9` speaks LSP through the `@codingame/monaco-vscode-api`
 *     services layer and expects the editor to be the `@codingame/monaco-vscode-editor-api`
 *     drop-in for `monaco-editor`. To make the language client and `@monaco-editor/react`
 *     operate on the SAME monaco instance, we:
 *       1. initialize the minimal vscode services via `initServices()` (auto-loads the
 *          configuration/languages/log/model service overrides), then
 *       2. point `@monaco-editor/react`'s `loader` at that same monaco module via
 *          `loader.config({ monaco })`.
 *     Both steps run once, lazily, only for LSP-enabled editors (see `prepareLspEnvironment`).
 *   - Heavy modules are pulled in with dynamic `import()` so the default (non-LSP) editor
 *     path and initial bundle are unaffected.
 *
 * Authentication: the app authenticates with a session/CSRF cookie (see `api/http.ts`,
 * `credentials: 'include'`). A browser WebSocket upgrade to the same backend origin carries
 * those cookies automatically, so no token needs to be placed on the WS URL. The backend
 * `LspBridge` authorizes the handshake via the `OperatorOrAdmin` policy + per-workspace
 * permission check before upgrading.
 *
 * Resilience (Requirement 1.11): if services fail to initialize, the socket fails to open, or
 * the connection drops, the language client is disposed and a `language-server-unavailable`
 * status is surfaced through the caller's status callback. Editing and saving continue to work
 * through the existing `CodeController` file endpoints, and the Monarch tokenizer keeps syntax
 * coloring alive.
 */

import { loader } from '@monaco-editor/react';
import { BASE_URL } from '../../../api/http';

/** Status of the language-server connection, surfaced to the IDE / StatusBar. */
export type LspStatus = 'connecting' | 'connected' | 'language-server-unavailable';

/** A running language-client connection that can be torn down. */
export interface LspClientHandle {
  /** Dispose the language client and close the underlying socket. Safe to call multiple times. */
  dispose: () => void;
}

export interface StartLspClientOptions {
  /** Full WebSocket URL of the LSP bridge, or omit and provide {@link workspaceId}. */
  lspEndpoint?: string;
  /** Workspace id used to derive the LSP bridge URL when {@link lspEndpoint} is not given. */
  workspaceId?: string;
  /** Language ids the client should handle. Defaults to `['hcl']`. */
  documentSelector?: string[];
  /** Receives connection status transitions. */
  onStatus?: (status: LspStatus) => void;
}

/**
 * Derive the LSP bridge WebSocket URL. Uses the same backend origin as the REST API
 * (`BASE_URL`), swapping the scheme to `ws`/`wss`, so cookies for that origin are sent on
 * the upgrade request.
 */
export function resolveLspEndpoint(options: StartLspClientOptions): string {
  if (options.lspEndpoint) return options.lspEndpoint;
  if (!options.workspaceId) {
    throw new Error('startTerraformLanguageClient requires either lspEndpoint or workspaceId');
  }
  // Reuse the REST API origin so the WS upgrade carries the same session cookie; swap scheme.
  const base = /^https:/i.test(BASE_URL)
    ? BASE_URL.replace(/^https:/i, 'wss:')
    : BASE_URL.replace(/^http:/i, 'ws:');
  return `${base}/api/v1/workspaces/${options.workspaceId}/lsp`;
}

/**
 * One-time preparation of the shared monaco/vscode environment for LSP-enabled editors.
 * Initializes the vscode services and repoints `@monaco-editor/react`'s loader at the same
 * monaco instance. Cached so it runs at most once per page. Resolves `true` on success and
 * `false` if the environment could not be prepared (caller then renders the editor without LSP).
 */
let lspEnvironmentPromise: Promise<boolean> | null = null;

export function prepareLspEnvironment(): Promise<boolean> {
  if (lspEnvironmentPromise) return lspEnvironmentPromise;

  lspEnvironmentPromise = (async () => {
    try {
      // Import the shared monaco instance and the services/worker helpers.
      const monaco = await import('@codingame/monaco-vscode-editor-api');
      const { initServices } = await import('monaco-languageclient/vscode/services');
      const { useWorkerFactory } = await import('monaco-languageclient/workerFactory');

      // Initialize the minimal set of vscode services (configuration, languages, log, model
      // are loaded automatically). Provide the standard editor worker so ancillary editor
      // features keep working; failures to spawn the worker are non-fatal to LSP.
      await initServices(
        {},
        {
          monacoWorkerFactory: (logger) => {
            useWorkerFactory({
              logger,
              getWorkerOverride: () =>
                new Worker(
                  new URL(
                    '@codingame/monaco-vscode-editor-api/esm/vs/editor/editor.worker.js',
                    import.meta.url,
                  ),
                  { type: 'module' },
                ),
            });
          },
        },
      );

      // Make @monaco-editor/react use the SAME monaco instance the language client drives.
      loader.config({ monaco: monaco as unknown as Parameters<typeof loader.config>[0]['monaco'] });

      return true;
    } catch (err) {
      // Reset so a later attempt can retry; the editor still renders without LSP.
      lspEnvironmentPromise = null;
      console.error('Failed to prepare LSP environment:', err);
      return false;
    }
  })();

  return lspEnvironmentPromise;
}

/** Wrap a browser WebSocket in the `IWebSocket` shape expected by vscode-ws-jsonrpc. */
function toSocket(webSocket: WebSocket) {
  return {
    send: (content: string) => webSocket.send(content),
    onMessage: (cb: (data: unknown) => void) => {
      webSocket.onmessage = (event: MessageEvent) => cb(event.data);
    },
    onError: (cb: (reason: unknown) => void) => {
      webSocket.onerror = (event: Event) => cb(event);
    },
    onClose: (cb: (code: number, reason: string) => void) => {
      webSocket.onclose = (event: CloseEvent) => cb(event.code, event.reason);
    },
    dispose: () => {
      if (
        webSocket.readyState === WebSocket.OPEN ||
        webSocket.readyState === WebSocket.CONNECTING
      ) {
        webSocket.close();
      }
    },
  };
}

/**
 * Open the LSP bridge WebSocket, create a `MonacoLanguageClient`, and start it against the
 * shared monaco instance. Returns a handle whose `dispose()` tears everything down.
 *
 * On any failure to establish/keep the connection, `onStatus('language-server-unavailable')`
 * is invoked and the client is disposed; the editor remains fully usable for editing/saving.
 */
export async function startTerraformLanguageClient(
  options: StartLspClientOptions,
): Promise<LspClientHandle> {
  const onStatus = options.onStatus ?? (() => {});
  const documentSelector = options.documentSelector ?? ['hcl'];

  const prepared = await prepareLspEnvironment();
  if (!prepared) {
    onStatus('language-server-unavailable');
    return { dispose: () => {} };
  }

  const url = resolveLspEndpoint(options);

  const [{ MonacoLanguageClient }, { WebSocketMessageReader, WebSocketMessageWriter }, lc] =
    await Promise.all([
      import('monaco-languageclient'),
      import('vscode-ws-jsonrpc'),
      import('vscode-languageclient/browser.js'),
    ]);

  const { CloseAction, ErrorAction } = lc;

  onStatus('connecting');

  return await new Promise<LspClientHandle>((resolve) => {
    let disposed = false;
    let started = false;
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    let languageClient: any = null;

    const webSocket = new WebSocket(url);

    const dispose = () => {
      if (disposed) return;
      disposed = true;
      try {
        languageClient?.dispose?.();
      } catch {
        /* best-effort */
      }
      try {
        if (
          webSocket.readyState === WebSocket.OPEN ||
          webSocket.readyState === WebSocket.CONNECTING
        ) {
          webSocket.close();
        }
      } catch {
        /* best-effort */
      }
    };

    const fail = (reason: unknown) => {
      if (reason) console.error('LSP connection error:', reason);
      onStatus('language-server-unavailable');
      dispose();
    };

    webSocket.onopen = async () => {
      if (disposed) {
        webSocket.close();
        return;
      }
      try {
        const socket = toSocket(webSocket);
        const reader = new WebSocketMessageReader(socket);
        const writer = new WebSocketMessageWriter(socket);

        languageClient = new MonacoLanguageClient({
          name: 'Terraform Language Client',
          clientOptions: {
            documentSelector,
            // Keep the editor alive on transient errors; never auto-restart against a dead
            // socket — the WS close handler drives the unavailable status instead.
            errorHandler: {
              error: () => ({ action: ErrorAction.Continue }),
              closed: () => ({ action: CloseAction.DoNotRestart }),
            },
          },
          messageTransports: { reader, writer },
        });

        await languageClient.start();
        started = true;
        onStatus('connected');
        resolve({ dispose });
      } catch (err) {
        fail(err);
        resolve({ dispose: () => {} });
      }
    };

    webSocket.onerror = (event) => {
      // If we never started, surface unavailable and resolve so the caller isn't left hanging.
      if (!started) {
        fail(event);
        resolve({ dispose: () => {} });
      } else {
        onStatus('language-server-unavailable');
      }
    };

    webSocket.onclose = () => {
      if (!started) {
        fail(null);
        resolve({ dispose: () => {} });
      } else if (!disposed) {
        // Mid-session drop: report unavailable and tear the client down.
        onStatus('language-server-unavailable');
        dispose();
      }
    };
  });
}
