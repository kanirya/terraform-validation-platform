# End-to-end specs (Playwright)

Browser-driven specs covering the platform's core user journeys (Requirements 18.1, 18.2):

| Spec | Flow |
| --- | --- |
| `specs/login.spec.ts` | Sign-in form, invalid-credential rejection, successful sign-in |
| `specs/workspace-create.spec.ts` | Local-source workspace wizard + validation guard |
| `specs/run-trigger.spec.ts` | Queue a plan from Overview, open the run, see it in run history |
| `specs/editor.spec.ts` | The `⚡ Code` IDE: explorer, Quick Open → Monaco, Problems/Terminal panels, settings |

Every spec reports an explicit pass/fail through the configured reporters: `list` on the console,
plus `reports/junit.xml`, `reports/results.json`, and an HTML report in `reports/html`.

## Requires a running platform

These specs drive a real deployment — they do **not** start one. Before running them, bring up the
API and the frontend (for example `docker compose up`, or the API plus `npm run dev` in
`packages/frontend`) and make sure you can sign in by hand.

## Setup

```bash
cd e2e
npm install
npm run install:browsers   # downloads the Chromium build Playwright drives
```

## Run

```bash
npm test                   # headless, all specs
npm run test:headed        # watch it drive the browser
npm test -- specs/login.spec.ts
npm run report             # open the HTML report from the last run
```

## Configuration

All settings come from environment variables, so the same suite can point at local, staging, or a
container deployment.

| Variable | Default | Purpose |
| --- | --- | --- |
| `E2E_BASE_URL` | `http://localhost:5173` | Frontend origin under test |
| `E2E_EMAIL` | `admin@example.com` | Sign-in email |
| `E2E_PASSWORD` | `Password123!` | Sign-in password |
| `E2E_TF_DIR` | `<repo>/test-terraform` | Terraform directory the workspace wizard uses |
| `E2E_TFVARS` | `<repo>/test-terraform/terraform.tfvars.json` | tfvars file the wizard uses |
| `E2E_WORKSPACE_NAME` | *(unset)* | Pin the run-trigger and editor flows to a specific workspace |

Example:

```bash
E2E_BASE_URL=https://tfvp.example.com E2E_EMAIL=e2e@example.com E2E_PASSWORD='…' npm test
```

## Fixture expectations

- The sign-in account needs at least the `operator` role so it can create workspaces and queue runs.
- `E2E_WORKSPACE_NAME` (or the first workspace in the org) is used by the run-trigger and editor
  flows; when the org has no workspaces, they create a throwaway `e2e-fixture-*` one.
- Queueing a plan requires `AWS_ACCESS_KEY_ID` and `AWS_SECRET_ACCESS_KEY` as workspace variables.
  Without them the platform declines to queue, and the run-trigger spec reports itself as skipped
  with that reason instead of failing on an environment gap.
- Specs run serially (`workers: 1`) because they share platform state.

## Layout

```
e2e/
  playwright.config.ts   baseURL, timeouts, reporters, artifacts
  specs/                 one file per user journey
  support/               shared helpers: env config, auth, workspace, editor
  reports/               generated — JUnit / JSON / HTML output and failure artifacts
```
