import React, { createContext, useContext, useState, useCallback, useRef } from 'react';
import * as RadixToast from '@radix-ui/react-toast';
import type { ToastNotification } from '../../types';
import styles from './Toast.module.css';

/* ── Types ── */

export interface ToastOptions {
  type: 'success' | 'error' | 'warning' | 'info';
  message: string;
  duration?: number;
}

/* ── Context ── */

interface ToastContextValue {
  addToast: (notification: Omit<ToastNotification, 'id'>) => void;
  removeToast: (id: string) => void;
  showToast: (options: ToastOptions) => void;
  dismissAll: () => void;
}

const ToastContext = createContext<ToastContextValue | null>(null);

export function useToast(): ToastContextValue {
  const ctx = useContext(ToastContext);
  if (!ctx) throw new Error('useToast must be used within a ToastProvider');
  return ctx;
}

/* ── Single Toast ── */

interface ToastItemProps {
  toast: ToastNotification;
  onRemove: (id: string) => void;
}

const ToastItem: React.FC<ToastItemProps> = ({ toast, onRemove }) => {
  const duration = toast.duration ?? 5000;

  return (
    <RadixToast.Root
      className={[styles.toast, styles[toast.type]].join(' ')}
      duration={duration}
      onOpenChange={(open) => { if (!open) onRemove(toast.id); }}
    >
      <RadixToast.Description className={styles.message}>
        {toast.message}
      </RadixToast.Description>
      <RadixToast.Close
        className={styles.closeBtn}
        aria-label="Dismiss notification"
      >
        ✕
      </RadixToast.Close>
    </RadixToast.Root>
  );
};

/* ── Provider ── */

export const ToastProvider: React.FC<{ children: React.ReactNode }> = ({ children }) => {
  const [toasts, setToasts] = useState<ToastNotification[]>([]);
  const counter = useRef(0);

  const addToast = useCallback((notification: Omit<ToastNotification, 'id'>) => {
    const id = `toast-${++counter.current}-${Date.now()}`;
    setToasts((prev) => [...prev, { ...notification, id }]);
  }, []);

  const removeToast = useCallback((id: string) => {
    setToasts((prev) => prev.filter((t) => t.id !== id));
  }, []);

  const showToast = useCallback((options: ToastOptions) => {
    addToast({
      type: options.type,
      message: options.message,
      duration: options.duration,
    });
  }, [addToast]);

  const dismissAll = useCallback(() => {
    setToasts([]);
  }, []);

  return (
    <ToastContext.Provider value={{ addToast, removeToast, showToast, dismissAll }}>
      <RadixToast.Provider swipeDirection="right">
        {children}
        {toasts.map((t) => (
          <ToastItem key={t.id} toast={t} onRemove={removeToast} />
        ))}
        <RadixToast.Viewport className={styles.toastContainer} label="Notifications" />
      </RadixToast.Provider>
    </ToastContext.Provider>
  );
};

export default ToastProvider;
