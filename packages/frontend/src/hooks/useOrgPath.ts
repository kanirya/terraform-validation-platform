import { useParams } from 'react-router-dom';

/** Returns the org-scoped base path, e.g. "/app/local" or "/app/my-org" */
export function useOrgPath(): string {
  const { orgSlug } = useParams<{ orgSlug: string }>();
  return `/app/${orgSlug || 'local'}`;
}
