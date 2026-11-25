import React from 'react';
import { Navigate, useLocation } from 'react-router-dom';
import { useAuth } from '../../contexts/AuthContext';
import BrandedLoader from './BrandedLoader';

interface RequireAuthProps {
  children: React.ReactNode;
}

/**
 * Protects routes that require authentication.
 * If the user is not authenticated, redirects to /login and preserves
 * the attempted location so the user can be sent back after login.
 */
const RequireAuth: React.FC<RequireAuthProps> = ({ children }) => {
  const { isAuthenticated, isLoading } = useAuth();
  const location = useLocation();

  if (isLoading) {
    return <BrandedLoader fullScreen />;
  }

  if (!isAuthenticated) {
    return <Navigate to="/login" state={{ from: location }} replace />;
  }

  return <>{children}</>;
};

export default RequireAuth;
