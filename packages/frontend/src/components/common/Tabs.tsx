import React from 'react';
import * as RadixTabs from '@radix-ui/react-tabs';
import styles from './Tabs.module.css';

export interface Tab {
  id: string;
  label: string;
  content: React.ReactNode;
}

export interface TabsProps {
  tabs: Tab[];
  activeTab: string;
  onTabChange: (id: string) => void;
  className?: string;
}

export const Tabs: React.FC<TabsProps> = ({ tabs, activeTab, onTabChange, className }) => {
  return (
    <RadixTabs.Root
      className={className}
      value={activeTab}
      onValueChange={onTabChange}
    >
      <RadixTabs.List className={styles.tablist}>
        {tabs.map((tab) => {
          const selected = tab.id === activeTab;
          return (
            <RadixTabs.Trigger
              key={tab.id}
              value={tab.id}
              className={[styles.tab, selected ? styles.active : ''].filter(Boolean).join(' ')}
            >
              {tab.label}
            </RadixTabs.Trigger>
          );
        })}
      </RadixTabs.List>
      {tabs.map((tab) => (
        <RadixTabs.Content key={tab.id} value={tab.id} className={styles.panel}>
          {tab.content}
        </RadixTabs.Content>
      ))}
    </RadixTabs.Root>
  );
};

export default Tabs;
