import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import { createRequire } from 'node:module';
import { fileURLToPath, pathToFileURL } from 'node:url';

const require = createRequire(import.meta.url);

/**
 * `@codingame/monaco-vscode-api` (pulled in by `monaco-languageclient`'s LSP integration)
 * exposes hundreds of deep modules through a wildcard `exports` map
 * (`"./vscode/*": "./vscode/src/*.js"`). Node resolves these fine, but Rollup's build-mode
 * resolver fails on the wildcard, aborting `vite build` with
 * "Rollup failed to resolve import @codingame/monaco-vscode-api/vscode/...".
 *
 * This plugin resolves those (and sibling `@codingame/monaco-vscode-*` service-override deep
 * imports) via Node's own module resolution so the LSP editor bundle builds. It is scoped to
 * the `@codingame/*` namespace, so it never interferes with application code resolution.
 */
function codingameVscodeApiResolver(): Plugin {
  const scoped = /^@codingame\/monaco-vscode-[^/]+\/.+/;
  return {
    name: 'codingame-monaco-vscode-api-resolver',
    enforce: 'pre',
    resolveId(source) {
      if (!scoped.test(source)) return null;
      try {
        const resolved = require.resolve(source);
        return resolved;
      } catch {
        try {
          // Fall back to import.meta.resolve for pure-ESM subpaths without a CJS entry.
          const url = (import.meta as unknown as { resolve?: (s: string) => string }).resolve?.(
            source,
          );
          return url ? fileURLToPath(url) : null;
        } catch {
          return null;
        }
      }
    },
  };
}

void pathToFileURL; // reserved for future asset URL handling

export default defineConfig({
  plugins: [codingameVscodeApiResolver(), react()],
  // The monaco/vscode editor worker is loaded as an ES module worker
  // (`new Worker(new URL(...), { type: 'module' })`). ES worker output supports the
  // code-splitting Rollup performs for these dependency chunks; the default IIFE format
  // does not, so it must be set explicitly.
  worker: {
    format: 'es',
  },
  server: {
    proxy: {
      '/api': 'http://localhost:5000',
    },
  },
});
