import { expect, type Locator, type Page } from '@playwright/test';
import { openWorkspaceTab } from './workspace';

/**
 * The IDE's activity-bar buttons are icon-only (emoji glyphs), so their `title` is the stable
 * handle: "Explorer", "Search", "AI Assistant", "Problems", "Terminal", "Editor Settings".
 */
export function activityBarButton(page: Page, title: string): Locator {
  return page.getByTitle(title, { exact: true });
}

/** Text shown in the editor area while no file is open. */
export const WELCOME_TEXT = 'Open a file from the explorer to start editing';

/** Opens the workspace's "⚡ Code" tab and waits for the IDE to mount. */
export async function openCodeTab(page: Page): Promise<void> {
  await openWorkspaceTab(page, /Code/);
  await expect(
    page.getByText(WELCOME_TEXT),
    'The Code tab should mount the IDE with an empty editor area',
  ).toBeVisible();
}

/**
 * Opens a file through Quick Open (Ctrl+P) and waits for the editor to mount it.
 *
 * Quick Open is used instead of clicking the file tree because the tree is virtualized: the
 * overlay's ranked list is a stable, keyboard-driven entry point into the same open-file path.
 */
export async function quickOpenFile(page: Page, query: string): Promise<void> {
  await page.keyboard.press('Control+p');

  const input = page.getByPlaceholder('Search files by name...');
  await expect(input, 'Ctrl+P should reveal the Quick Open overlay').toBeVisible();
  await input.fill(query);

  // Enter opens the top-ranked result and dismisses the overlay; if nothing matched the
  // overlay stays open, which surfaces here as a clear failure rather than a silent pass.
  await input.press('Enter');
  await expect(
    input,
    `Quick Open should have matched a file for "${query}" and closed after opening it`,
  ).toBeHidden();

  await expect(monacoEditor(page)).toBeVisible();
}

/** The mounted Monaco code editor. */
export function monacoEditor(page: Page): Locator {
  return page.locator('.monaco-editor').first();
}
