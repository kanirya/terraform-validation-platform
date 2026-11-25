import { useState, useEffect } from 'react';
import styles from './SecurityPage.module.css';
import { fetchApi } from '../api/http';

interface Session { id: string; ipAddress: string; userAgent: string; createdAt: string; lastActivityAt: string; isCurrent: boolean; }
interface SecurityEvent { id: string; eventType: string; ipAddress: string; severity: string; details: string; timestamp: string; }

export default function SecurityPage() {
  const [sessions, setSessions] = useState<Session[]>([]);
  const [events, setEvents] = useState<SecurityEvent[]>([]);

  useEffect(() => {
    fetchApi<Session[]>('/api/v1/auth/sessions').then(setSessions).catch(() => {});
    fetchApi<SecurityEvent[]>('/api/v1/auth/security-events').then(setEvents).catch(() => {});
  }, []);

  const revoke = async (id: string) => {
    await fetchApi(`/api/v1/auth/sessions/${id}/revoke`, { method: 'POST' });
    setSessions(s => s.filter(x => x.id !== id));
  };

  const revokeAll = async () => {
    await fetchApi('/api/v1/auth/sessions/revoke-all', { method: 'POST' });
    setSessions(s => s.filter(x => x.isCurrent));
  };

  const severityColor = (s: string) => s === 'critical' ? '#e81123' : s === 'warning' ? '#f59e0b' : '#6b7280';

  return (
    <div className={styles.container}>
      <h2>Active Sessions</h2>
      <button className={styles.revokeAllBtn} onClick={revokeAll}>Revoke All Other Sessions</button>
      <div className={styles.list}>
        {sessions.map(s => (
          <div key={s.id} className={`${styles.card} ${s.isCurrent ? styles.current : ''}`}>
            <div className={styles.cardHeader}>
              <span className={styles.device}>{parseUA(s.userAgent)}</span>
              {s.isCurrent && <span className={styles.badge}>Current</span>}
            </div>
            <div className={styles.meta}>IP: {s.ipAddress} · Last active: {timeAgo(s.lastActivityAt)}</div>
            {!s.isCurrent && <button className={styles.revokeBtn} onClick={() => revoke(s.id)}>Revoke</button>}
          </div>
        ))}
        {sessions.length === 0 && <p className={styles.empty}>No active sessions</p>}
      </div>

      <h2>Security Activity</h2>
      <div className={styles.list}>
        {events.map(e => (
          <div key={e.id} className={styles.eventRow}>
            <span className={styles.dot} style={{ background: severityColor(e.severity) }} />
            <span className={styles.eventType}>{e.eventType.replace(/_/g, ' ')}</span>
            <span className={styles.eventMeta}>{e.ipAddress} · {new Date(e.timestamp).toLocaleString()}</span>
            {e.details && <span className={styles.eventDetails}>{e.details}</span>}
          </div>
        ))}
        {events.length === 0 && <p className={styles.empty}>No security events</p>}
      </div>
    </div>
  );
}

function parseUA(ua: string): string {
  if (ua.includes('Windows')) return '🖥️ Windows';
  if (ua.includes('Mac')) return '🖥️ macOS';
  if (ua.includes('Linux')) return '🖥️ Linux';
  if (ua.includes('iPhone') || ua.includes('iPad')) return '📱 iOS';
  if (ua.includes('Android')) return '📱 Android';
  return '🌐 Unknown';
}

function timeAgo(iso: string): string {
  const diff = Date.now() - new Date(iso).getTime();
  const mins = Math.floor(diff / 60000);
  if (mins < 1) return 'just now';
  if (mins < 60) return `${mins}m ago`;
  const hrs = Math.floor(mins / 60);
  if (hrs < 24) return `${hrs}h ago`;
  return `${Math.floor(hrs / 24)}d ago`;
}
