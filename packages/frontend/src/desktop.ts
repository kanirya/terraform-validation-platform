/**
 * Desktop-native behavior: removes browser-like interactions.
 * Only active when running inside Tauri.
 */
export function initDesktopBehavior() {
  if (!(window as any).__TAURI_INTERNALS__) return;

  document.body.classList.add('desktop-app');

  // Disable browser right-click context menu (except on inputs)
  document.addEventListener('contextmenu', (e) => {
    const el = e.target as HTMLElement;
    if (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.isContentEditable) return;
    e.preventDefault();
  });

  // Disable web-like keyboard shortcuts
  document.addEventListener('keydown', (e) => {
    if ((e.ctrlKey && e.key === 'r') || e.key === 'F5') e.preventDefault();
    if (e.ctrlKey && e.key === 'u') e.preventDefault();
    if (e.ctrlKey && e.key === 'p') e.preventDefault();
    if (e.ctrlKey && e.key === 's') e.preventDefault();
  });
}
