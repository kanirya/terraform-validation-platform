import React, { useState } from 'react';
import * as DropdownMenu from '@radix-ui/react-dropdown-menu';
import styles from './Dropdown.module.css';

export interface DropdownItem {
  id: string;
  label: string;
}

export interface DropdownProps {
  label: string;
  items: DropdownItem[];
  onSelect: (id: string) => void;
  className?: string;
}

export const Dropdown: React.FC<DropdownProps> = ({ label, items, onSelect, className }) => {
  const [open, setOpen] = useState(false);

  return (
    <DropdownMenu.Root open={open} onOpenChange={setOpen}>
      <span className={[styles.container, className].filter(Boolean).join(' ')}>
        <DropdownMenu.Trigger className={styles.trigger}>
          {label}
          <span
            className={[styles.arrow, open ? styles.arrowOpen : ''].filter(Boolean).join(' ')}
            aria-hidden="true"
          >
            ▼
          </span>
        </DropdownMenu.Trigger>
      </span>
      <DropdownMenu.Portal>
        <DropdownMenu.Content className={styles.menu} align="start" sideOffset={4}>
          {items.map((item) => (
            <DropdownMenu.Item
              key={item.id}
              className={styles.item}
              onSelect={() => onSelect(item.id)}
            >
              {item.label}
            </DropdownMenu.Item>
          ))}
        </DropdownMenu.Content>
      </DropdownMenu.Portal>
    </DropdownMenu.Root>
  );
};

export default Dropdown;
