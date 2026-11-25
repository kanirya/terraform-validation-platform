import React from 'react';
import * as Dialog from '@radix-ui/react-dialog';
import styles from './Modal.module.css';

export interface ModalProps {
  open: boolean;
  onClose: () => void;
  title?: string;
  children: React.ReactNode;
}

// Screen-reader-only style used to keep an accessible dialog title present
// even when no visible title is provided (Radix requires a Dialog.Title).
const srOnly: React.CSSProperties = {
  position: 'absolute',
  width: 1,
  height: 1,
  padding: 0,
  margin: -1,
  overflow: 'hidden',
  clip: 'rect(0, 0, 0, 0)',
  whiteSpace: 'nowrap',
  border: 0,
};

export const Modal: React.FC<ModalProps> = ({ open, onClose, title, children }) => {
  // This Modal is fully controlled and does not render a `Dialog.Trigger`, so Radix's built-in
  // focus restoration (which targets the trigger ref) has nothing to return focus to. Capture the
  // element that had focus when the modal opened and restore it on close so keyboard/screen-reader
  // users land back on the opener (Requirement 10.3).
  const openerRef = React.useRef<HTMLElement | null>(null);

  React.useEffect(() => {
    if (open) {
      openerRef.current = (document.activeElement as HTMLElement | null) ?? null;
    }
  }, [open]);

  return (
    <Dialog.Root open={open} onOpenChange={(next) => { if (!next) onClose(); }}>
      <Dialog.Portal>
        <Dialog.Overlay className={styles.overlay} />
        <Dialog.Content
          className={styles.modal}
          aria-label={title}
          onCloseAutoFocus={(event) => {
            const opener = openerRef.current;
            if (opener && typeof opener.focus === 'function') {
              // Preventing the default stops Radix from focusing its (absent) trigger ref.
              event.preventDefault();
              opener.focus();
            }
          }}
        >
          <Dialog.Close asChild>
            <button className={styles.closeBtn} aria-label="Close dialog">
              ✕
            </button>
          </Dialog.Close>
          {title ? (
            <Dialog.Title style={{ marginBottom: 'var(--space-4)', fontSize: 'var(--font-size-lg)' }}>
              {title}
            </Dialog.Title>
          ) : (
            <Dialog.Title style={srOnly}>Dialog</Dialog.Title>
          )}
          {children}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
};

export default Modal;
