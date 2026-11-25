import type { MessageCatalog } from '../translate';

// English message catalog — the single source of truth for user-facing Studio text.
// Adding a new locale means adding a sibling catalog with the same keys; no component changes
// are required (Requirement 25.7). Keys are grouped by area using dot notation.
export const en: MessageCatalog = {
  // Common actions / labels
  'common.save': 'Save',
  'common.saving': 'Saving…',
  'common.cancel': 'Cancel',
  'common.delete': 'Delete',
  'common.retry': 'Retry',
  'common.close': 'Close',
  'common.loading': 'Loading…',

  // Theme controls
  'theme.label': 'Theme',
  'theme.light': 'Light',
  'theme.dark': 'Dark',
  'theme.system': 'System',
  'theme.toggle': 'Toggle theme',

  // Studio loading state (Requirement 25.5)
  'studio.loading.title': 'Loading design',
  'studio.loading.description': 'Fetching your infrastructure design…',

  // Studio empty canvas state (Requirement 25.5)
  'studio.empty.title': 'Your canvas is empty',
  'studio.empty.description': 'Add a resource from the palette to start designing your infrastructure.',
  'studio.empty.action': 'Add a resource',

  // Studio error state (Requirement 25.6 — user-facing, no stack traces)
  'studio.error.title': 'Something went wrong',
  'studio.error.description': 'We could not complete that action. Please try again.',

  // Comments & review panel (Requirements 13.1–13.5)
  'studio.comments.title': 'Comments',
  'studio.comments.empty':
    'No comments yet. Pin a comment to a resource or the canvas to start a discussion.',
  'studio.comments.new': 'Add a comment…',
  'studio.comments.send': 'Comment',
  'studio.comments.reply': 'Reply',
  'studio.comments.replyPlaceholder': 'Write a reply…',
  'studio.comments.resolve': 'Resolve',
  'studio.comments.reopen': 'Reopen',
  'studio.comments.resolved': 'Resolved',
  'studio.comments.showResolved': 'Show resolved',
  'studio.comments.hideResolved': 'Hide resolved',
  'studio.comments.anchorPrefix': 'On {anchor}',

  // Version history panel (Requirements 14.4, 14.5, 14.7)
  'studio.versions.title': 'Version history',
  'studio.versions.empty': 'No versions yet. Save your design to record a version.',
  'studio.versions.restore': 'Restore',
  'studio.versions.autosave': 'Autosave',
  'studio.versions.unlabeled': 'Saved version',
  'studio.versions.current': 'Current',

  // Autosave indicator (Requirement 14.7)
  'studio.autosave.saving': 'Saving…',
  'studio.autosave.saved': 'All changes saved',
  'studio.autosave.pending': 'Unsaved changes',
  'studio.autosave.failed': 'Save failed — retrying',
  'studio.autosave.retry': 'Retry now',
};

export default en;
