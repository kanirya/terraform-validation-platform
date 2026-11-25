import { defineConfig, devices } from '@playwright/test';
import { BASE_URL } from './support/env';

/**
 * Playwright configuration for the platform's end-to-end suite (Requirement 18.1).
 *
 * The specs run against an already-running platform instance: the Vite frontend
 * (default http://localhost:5173) proxying `/api` to the API service. Point the suite at a
 * different deployment with `E2E_BASE_URL`.
 *
 * Reporters are configured so every flow reports an explicit pass/fail result (Requirement 18.2):
 * `list` for human-readable console output, plus JUnit/JSON/HTML artifacts for CI ingestion.
 */
export default defineConfig({
  testDir: './specs',
  outputDir: './reports/artifacts',
  timeout: 90_000,
  expect: { timeout: 15_000 },
  // Flows share platform state (workspaces, runs), so keep execution serial and deterministic.
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: [
    ['list'],
    ['junit', { outputFile: 'reports/junit.xml' }],
    ['json', { outputFile: 'reports/results.json' }],
    ['html', { outputFolder: 'reports/html', open: 'never' }],
  ],
  use: {
    baseURL: BASE_URL,
    actionTimeout: 20_000,
    navigationTimeout: 45_000,
    trace: 'on-first-retry',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
    // Local/dev deployments frequently use self-signed certificates.
    ignoreHTTPSErrors: true,
  },
  projects: [
    {
      name: 'chromium',
      use: { ...devices['Desktop Chrome'] },
    },
  ],
});
