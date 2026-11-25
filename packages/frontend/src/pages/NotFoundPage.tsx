import React from 'react';
import { Link } from 'react-router-dom';

const NotFoundPage: React.FC = () => (
  <div style={{ textAlign: 'center', padding: 'var(--space-16) var(--space-4)' }}>
    <h1 style={{ fontSize: 'var(--font-size-2xl)', marginBottom: 'var(--space-4)' }}>404 — Page Not Found</h1>
    <p style={{ color: 'var(--text-secondary)', marginBottom: 'var(--space-6)' }}>
      The page you're looking for doesn't exist or has been moved.
    </p>
    <Link to="/workspaces" style={{ color: 'var(--color-info)', fontWeight: 'var(--font-weight-medium)' }}>
      Go to Workspaces
    </Link>
  </div>
);

export default NotFoundPage;
