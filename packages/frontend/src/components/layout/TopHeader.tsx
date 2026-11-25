import React, { useState, useRef, useEffect } from 'react';
import { useNavigate } from 'react-router-dom';
import Breadcrumbs from './Breadcrumbs';
import NotificationBell from '../common/NotificationBell';
import OfflineQueueIndicator from '../common/OfflineQueueIndicator';
import { useAuth } from '../../contexts/AuthContext';
import styles from './TopHeader.module.css';

interface TopHeaderProps {
  onMenuToggle: () => void;
  showMenuButton: boolean;
}

const TopHeader: React.FC<TopHeaderProps> = ({ onMenuToggle, showMenuButton }) => {
  const { user, logout } = useAuth();
  const navigate = useNavigate();
  const [menuOpen, setMenuOpen] = useState(false);
  const menuRef = useRef<HTMLDivElement>(null);

  const initials = user?.fullName
    ? user.fullName.split(' ').map(n => n[0]).join('').toUpperCase().slice(0, 2)
    : user?.email ? user.email[0].toUpperCase() : 'U';

  useEffect(() => {
    if (!menuOpen) return;
    const handler = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) setMenuOpen(false);
    };
    document.addEventListener('mousedown', handler);
    return () => document.removeEventListener('mousedown', handler);
  }, [menuOpen]);

  const handleLogout = () => {
    logout();
    navigate('/login');
  };

  return (
    <header className={styles.header}>
      <div className={styles.left}>
        {showMenuButton && (
          <button className={`${styles.iconBtn} ${styles.hamburger}`} onClick={onMenuToggle} aria-label="Toggle navigation menu">☰</button>
        )}
        <Breadcrumbs />
      </div>
      <div className={styles.right}>
        <OfflineQueueIndicator />
        <NotificationBell />
        <div className={styles.userMenu} ref={menuRef}>
          <button className={styles.avatarBtn} onClick={() => setMenuOpen(!menuOpen)} aria-label="User menu">
            <div className={styles.avatar}>{initials}</div>
          </button>
          {menuOpen && (
            <div className={styles.dropdown}>
              <div className={styles.dropdownHeader}>
                <span className={styles.dropdownName}>{user?.fullName ?? 'User'}</span>
                <span className={styles.dropdownEmail}>{user?.email ?? ''}</span>
              </div>
              <div className={styles.dropdownDivider} />
              <button className={styles.dropdownItem} onClick={() => { setMenuOpen(false); navigate('/profile'); }}>
                👤 My Profile
              </button>
              <button className={styles.dropdownItem} onClick={() => { setMenuOpen(false); navigate('/settings'); }}>
                ⚙ Settings
              </button>
              <div className={styles.dropdownDivider} />
              <button className={`${styles.dropdownItem} ${styles.dropdownLogout}`} onClick={handleLogout}>
                🚪 Sign Out
              </button>
            </div>
          )}
        </div>
      </div>
    </header>
  );
};

export default TopHeader;
