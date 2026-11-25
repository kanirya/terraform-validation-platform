import { Fragment, useState, useEffect, useCallback, useMemo } from 'react';
import {
  getAuditLogs,
  getAuditLogDetail,
  exportAuditLogsCsv,
  type AuditEntryDto,
  type AuditEntryDetailDto,
} from '../api/audit';
import styles from './AuditLogPage.module.css';

const fmt = new Intl.DateTimeFormat(undefined, { dateStyle: 'short', timeStyle: 'medium' });
const PAGE_SIZE = 50;

interface Filters {
  actor: string;
  action: string;
  resourceType: string;
  resourceId: string;
  dateFrom: string;
  dateTo: string;
  search: string;
}

const EMPTY_FILTERS: Filters = { actor: '', action: '', resourceType: '', resourceId: '', dateFrom: '', dateTo: '', search: '' };

/** Server-side filters supported by the API (Requirement 26.1/26.3). */
function serverFilters(f: Filters) {
  return { actor: f.actor, action: f.action, resourceType: f.resourceType, dateFrom: f.dateFrom, dateTo: f.dateTo };
}

/** Parse the JSON-encoded `details` payload if possible; falls back to the raw string. */
function parseDetails(details?: string): { parsed: Record<string, unknown> | null; raw?: string } {
  if (!details) return { parsed: null };
  try {
    const value = JSON.parse(details);
    return typeof value === 'object' && value !== null ? { parsed: value as Record<string, unknown> } : { parsed: null, raw: details };
  } catch {
    return { parsed: null, raw: details };
  }
}

export default function AuditLogPage() {
  const [entries, setEntries] = useState<AuditEntryDto[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [filters, setFilters] = useState<Filters>(EMPTY_FILTERS);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [expandedId, setExpandedId] = useState<string | null>(null);
  const [detail, setDetail] = useState<AuditEntryDetailDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [exporting, setExporting] = useState(false);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const res = await getAuditLogs({ page, pageSize: PAGE_SIZE, ...serverFilters(filters) });
      setEntries(res.items);
      setTotal(res.total);
    } catch (e: any) {
      setError(e?.message ?? 'Failed to load audit logs');
      setEntries([]);
      setTotal(0);
    } finally {
      setLoading(false);
    }
  }, [page, filters]);

  useEffect(() => { load(); }, [load]);

  // Client-side refinement for resource id and free-text search (Requirements 25.2, 25.3)
  // across the fields the API does not filter on directly.
  const visibleEntries = useMemo(() => {
    const rid = filters.resourceId.trim().toLowerCase();
    const term = filters.search.trim().toLowerCase();
    return entries.filter((e) => {
      if (rid && !(e.resourceId ?? '').toLowerCase().includes(rid)) return false;
      if (term) {
        const haystack = [e.action, e.resourceType, e.resourceId, e.actor, e.actorEmail, e.outcome]
          .filter(Boolean)
          .join(' ')
          .toLowerCase();
        if (!haystack.includes(term)) return false;
      }
      return true;
    });
  }, [entries, filters.resourceId, filters.search]);

  const expand = async (id: string) => {
    if (expandedId === id) { setExpandedId(null); setDetail(null); return; }
    setExpandedId(id);
    setDetail(null);
    setDetailLoading(true);
    try {
      setDetail(await getAuditLogDetail(id));
    } catch (e: any) {
      setError(e?.message ?? 'Failed to load audit entry detail');
    } finally {
      setDetailLoading(false);
    }
  };

  const downloadCsv = async () => {
    setExporting(true);
    setError(null);
    try {
      const blob = await exportAuditLogsCsv(serverFilters(filters));
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = 'audit-logs.csv';
      a.click();
      URL.revokeObjectURL(url);
    } catch (e: any) {
      setError(e?.message ?? 'Failed to export CSV');
    } finally {
      setExporting(false);
    }
  };

  const updateFilter = (key: keyof Filters, value: string) => {
    setFilters((f) => ({ ...f, [key]: value }));
    setPage(1);
    setExpandedId(null);
  };

  const clearFilters = () => { setFilters(EMPTY_FILTERS); setPage(1); setExpandedId(null); };

  const totalPages = Math.max(1, Math.ceil(total / PAGE_SIZE));

  return (
    <div className={styles.container}>
      <div className={styles.header}>
        <h1>Audit Log</h1>
        <button className={styles.csvBtn} onClick={downloadCsv} disabled={exporting}>
          {exporting ? 'Exporting…' : 'Download CSV'}
        </button>
      </div>

      <div className={styles.filters}>
        <input placeholder="Search descriptions & resources…" value={filters.search} onChange={(e) => updateFilter('search', e.target.value)} />
        <input placeholder="Actor" value={filters.actor} onChange={(e) => updateFilter('actor', e.target.value)} />
        <input placeholder="Action type" value={filters.action} onChange={(e) => updateFilter('action', e.target.value)} />
        <input placeholder="Resource type" value={filters.resourceType} onChange={(e) => updateFilter('resourceType', e.target.value)} />
        <input placeholder="Resource ID" value={filters.resourceId} onChange={(e) => updateFilter('resourceId', e.target.value)} />
        <input type="date" aria-label="From date" value={filters.dateFrom} onChange={(e) => updateFilter('dateFrom', e.target.value)} />
        <input type="date" aria-label="To date" value={filters.dateTo} onChange={(e) => updateFilter('dateTo', e.target.value)} />
        <button className={styles.clearBtn} onClick={clearFilters}>Clear</button>
      </div>

      {error && <div className={styles.error}>{error}</div>}

      <table className={styles.table}>
        <thead>
          <tr><th>Timestamp</th><th>Actor</th><th>Action</th><th>Resource</th><th>IP Address</th></tr>
        </thead>
        <tbody>
          {visibleEntries.map((e) => (
            <Fragment key={e.id}>
              <tr className={styles.row} onClick={() => expand(e.id)} aria-expanded={expandedId === e.id}>
                <td>{fmt.format(new Date(e.timestamp))}</td>
                <td>{e.actorEmail || e.actor || e.userId || '—'}</td>
                <td>{e.action}</td>
                <td>{e.resourceType}{e.resourceId ? `/${e.resourceId}` : ''}</td>
                <td>{e.ipAddress || '—'}</td>
              </tr>
              {expandedId === e.id && (
                <tr className={styles.detailRow}>
                  <td colSpan={5}>
                    {detailLoading ? <div className={styles.detailLoading}>Loading detail…</div> : <DetailPanel detail={detail} />}
                  </td>
                </tr>
              )}
            </Fragment>
          ))}
          {!loading && visibleEntries.length === 0 && (
            <tr><td colSpan={5} className={styles.empty}>No audit entries match the current filters.</td></tr>
          )}
          {loading && (
            <tr><td colSpan={5} className={styles.empty}>Loading…</td></tr>
          )}
        </tbody>
      </table>

      <div className={styles.pagination}>
        <button disabled={page <= 1 || loading} onClick={() => setPage((p) => Math.max(1, p - 1))}>Previous</button>
        <span>Page {page} of {totalPages} · {total} entr{total === 1 ? 'y' : 'ies'}</span>
        <button disabled={page >= totalPages || loading} onClick={() => setPage((p) => p + 1)}>Next</button>
      </div>
    </div>
  );
}

/** Detail panel showing the full payload, including before/after values for change events. */
function DetailPanel({ detail }: { detail: AuditEntryDetailDto | null }) {
  if (!detail) return <div className={styles.detailLoading}>No detail available.</div>;

  const { parsed, raw } = parseDetails(detail.details);
  const before = parsed?.before ?? (parsed as any)?.old ?? null;
  const after = parsed?.after ?? (parsed as any)?.new ?? null;
  const hasBeforeAfter = before !== null || after !== null;

  const meta: Array<[string, string | undefined]> = [
    ['Actor', detail.actorEmail || detail.actor],
    ['User ID', detail.userId],
    ['Outcome', detail.outcome],
    ['Resource', `${detail.resourceType}${detail.resourceId ? `/${detail.resourceId}` : ''}`],
    ['IP Address', detail.ipAddress],
    ['Environment', detail.targetEnvironment],
    ['Run ID', detail.targetRunId],
    ['Correlation ID', detail.correlationId],
  ];

  return (
    <div className={styles.detail}>
      <dl className={styles.meta}>
        {meta.filter(([, v]) => v).map(([k, v]) => (
          <div key={k} className={styles.metaItem}><dt>{k}</dt><dd>{v}</dd></div>
        ))}
      </dl>

      {hasBeforeAfter ? (
        <div className={styles.beforeAfter}>
          <div>
            <h4>Before</h4>
            <pre className={styles.payload}>{before === null ? '—' : JSON.stringify(before, null, 2)}</pre>
          </div>
          <div>
            <h4>After</h4>
            <pre className={styles.payload}>{after === null ? '—' : JSON.stringify(after, null, 2)}</pre>
          </div>
        </div>
      ) : parsed ? (
        <pre className={styles.payload}>{JSON.stringify(parsed, null, 2)}</pre>
      ) : raw ? (
        <pre className={styles.payload}>{raw}</pre>
      ) : (
        <div className={styles.detailLoading}>No additional payload for this event.</div>
      )}
    </div>
  );
}
