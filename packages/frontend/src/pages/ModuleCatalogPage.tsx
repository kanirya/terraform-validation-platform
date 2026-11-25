import React, { useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { searchModules } from '../api/registry';
import { useOrgPath } from '../hooks/useOrgPath';
import styles from './ModuleCatalogPage.module.css';

const PAGE_SIZE = 20;

const numberFmt = new Intl.NumberFormat();

const ModuleCatalogPage: React.FC = () => {
  const orgPath = useOrgPath();
  const [searchParams, setSearchParams] = useSearchParams();

  const activeQuery = searchParams.get('q') ?? '';
  const page = Math.max(1, parseInt(searchParams.get('page') ?? '1', 10) || 1);
  const [input, setInput] = useState(activeQuery);

  const { data, isLoading, isError, error, isFetching } = useQuery({
    queryKey: ['registry-modules', activeQuery, page],
    queryFn: () => searchModules(activeQuery || undefined, page, PAGE_SIZE),
  });

  const submitSearch = (e: React.FormEvent) => {
    e.preventDefault();
    const next = new URLSearchParams();
    if (input.trim()) next.set('q', input.trim());
    next.set('page', '1');
    setSearchParams(next);
  };

  const clearSearch = () => {
    setInput('');
    setSearchParams(new URLSearchParams());
  };

  const goToPage = (target: number) => {
    const next = new URLSearchParams();
    if (activeQuery) next.set('q', activeQuery);
    next.set('page', String(target));
    setSearchParams(next);
  };

  const total = data?.totalCount ?? 0;
  const totalPages = Math.max(1, Math.ceil(total / PAGE_SIZE));
  const modules = data?.items ?? [];

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <div>
          <h1 className={styles.title}>Module Registry</h1>
          <p className={styles.subtitle}>Browse and search reusable Terraform modules published to your organization.</p>
        </div>
      </div>

      <form className={styles.searchRow} onSubmit={submitSearch} role="search">
        <input
          className={styles.searchInput}
          value={input}
          onChange={(e) => setInput(e.target.value)}
          placeholder="Search by name, namespace, provider, or description..."
          aria-label="Search modules"
        />
        <button type="submit" className={styles.searchBtn}>Search</button>
        {activeQuery && (
          <button type="button" className={styles.clearBtn} onClick={clearSearch}>Clear</button>
        )}
      </form>

      {activeQuery && (
        <div className={styles.resultMeta}>
          {isLoading ? 'Searching…' : `${numberFmt.format(total)} result${total === 1 ? '' : 's'} for “${activeQuery}”`}
        </div>
      )}

      {isLoading && <div className={styles.state}>Loading modules…</div>}
      {isError && <div className={styles.error}>Failed to load modules: {(error as Error)?.message ?? 'Unknown error'}</div>}

      {!isLoading && !isError && modules.length === 0 && (
        <div className={styles.empty}>
          {activeQuery
            ? 'No modules match your search. Try a different term.'
            : 'No modules have been published to this organization yet.'}
        </div>
      )}

      {modules.length > 0 && (
        <ul className={styles.list}>
          {modules.map((m) => (
            <li key={m.id}>
              <Link to={`${orgPath}/registry/${m.id}`} className={styles.card}>
                <div className={styles.cardMain}>
                  <div className={styles.cardHeader}>
                    <span className={styles.moduleName}>{m.namespace}/{m.name}</span>
                    <span className={styles.providerBadge}>{m.provider}</span>
                  </div>
                  <p className={styles.cardDesc}>{m.description || 'No description provided.'}</p>
                </div>
                <div className={styles.cardMeta}>
                  <span className={styles.version}>
                    {m.latestVersion ? `v${m.latestVersion}` : 'No versions'}
                  </span>
                  <span className={styles.downloads} title="Total downloads">
                    ↓ {numberFmt.format(m.downloadCount)}
                  </span>
                </div>
              </Link>
            </li>
          ))}
        </ul>
      )}

      {totalPages > 1 && (
        <div className={styles.pagination}>
          <button className={styles.pageBtn} disabled={page <= 1 || isFetching} onClick={() => goToPage(page - 1)}>
            ‹ Prev
          </button>
          <span className={styles.pageInfo}>Page {page} of {totalPages}</span>
          <button className={styles.pageBtn} disabled={page >= totalPages || isFetching} onClick={() => goToPage(page + 1)}>
            Next ›
          </button>
        </div>
      )}
    </div>
  );
};

export default ModuleCatalogPage;
