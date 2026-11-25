//! SQLite-backed offline operation queue.
//!
//! While the desktop application is offline, user-initiated *write* operations
//! (run triggers, variable updates, workspace settings changes, ...) are
//! persisted to a local SQLite database. When connectivity is restored the
//! frontend replays them in FIFO order against the API backend, removing each
//! operation on success and marking it failed (without blocking the rest) on
//! failure.
//!
//! Implements Requirement 4:
//!   - 4.1 persist write operations in a local SQLite database while offline
//!   - 4.2 replay in FIFO order (ordering owned here, replay driven by the UI)
//!   - 4.3 remove on success
//!   - 4.4 mark failed + keep in queue on failure (continue with the rest)
//!   - 4.5 expose pending count for the header badge
//!   - 4.6 list / reorder / cancel operations before replay
//!
//! The command layer stores/reads through a single managed [`Connection`]
//! (see [`init`]). All SQL lives in small pure functions that take a
//! `&Connection`, so the behaviour is unit-testable against an in-memory DB.

use rusqlite::{params, Connection};
use serde::{Deserialize, Serialize};
use std::sync::Mutex;
use tauri::{AppHandle, Manager, State};

/// Managed SQLite connection for the offline queue.
pub struct DbState(pub Mutex<Connection>);

/// A single queued write operation.
#[derive(Debug, Clone, Serialize, Deserialize, PartialEq)]
pub struct QueuedOperation {
    pub id: i64,
    /// Human-readable operation category, e.g. `"run.trigger"` or `"variable.update"`.
    pub operation_type: String,
    /// HTTP method used when replaying, e.g. `"POST"`, `"PUT"`, `"PATCH"`, `"DELETE"`.
    pub method: String,
    /// API path (relative to the configured backend URL) to replay against.
    pub url: String,
    /// JSON request body captured at enqueue time (empty string when none).
    pub payload: String,
    /// One of `pending`, `failed`, `cancelled`. Successful operations are removed.
    pub status: String,
    /// Failure detail recorded on the last failed replay attempt, if any.
    pub error: Option<String>,
    /// FIFO ordering key. Lower positions replay first.
    pub position: i64,
    pub created_at: String,
}

/// Status constants to avoid stringly-typed drift.
pub const STATUS_PENDING: &str = "pending";
pub const STATUS_FAILED: &str = "failed";
pub const STATUS_CANCELLED: &str = "cancelled";

/// Create the queue table (and lightly migrate legacy installs).
pub fn create_schema(conn: &Connection) -> rusqlite::Result<()> {
    conn.execute(
        "CREATE TABLE IF NOT EXISTS queue (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            operation_type TEXT NOT NULL,
            method TEXT NOT NULL DEFAULT 'POST',
            url TEXT NOT NULL DEFAULT '',
            payload TEXT NOT NULL DEFAULT '',
            status TEXT NOT NULL DEFAULT 'pending',
            error TEXT,
            position INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL DEFAULT (datetime('now'))
        )",
        [],
    )?;

    // Legacy databases created by an earlier build only had
    // (id, operation_type, payload, status, created_at). Add the newer columns
    // if they are missing; SQLite errors on duplicate columns, which we ignore.
    for stmt in [
        "ALTER TABLE queue ADD COLUMN method TEXT NOT NULL DEFAULT 'POST'",
        "ALTER TABLE queue ADD COLUMN url TEXT NOT NULL DEFAULT ''",
        "ALTER TABLE queue ADD COLUMN error TEXT",
        "ALTER TABLE queue ADD COLUMN position INTEGER NOT NULL DEFAULT 0",
    ] {
        let _ = conn.execute(stmt, []);
    }
    Ok(())
}

/// The next FIFO position: one past the current maximum (0 when empty).
fn next_position(conn: &Connection) -> rusqlite::Result<i64> {
    conn.query_row(
        "SELECT COALESCE(MAX(position), -1) + 1 FROM queue",
        [],
        |row| row.get(0),
    )
}

/// Insert a new pending operation at the tail of the queue and return it.
pub fn insert_operation(
    conn: &Connection,
    operation_type: &str,
    method: &str,
    url: &str,
    payload: &str,
) -> rusqlite::Result<QueuedOperation> {
    let position = next_position(conn)?;
    conn.execute(
        "INSERT INTO queue (operation_type, method, url, payload, status, position)
         VALUES (?1, ?2, ?3, ?4, 'pending', ?5)",
        params![operation_type, method, url, payload, position],
    )?;
    let id = conn.last_insert_rowid();
    get_operation(conn, id).map(|op| op.expect("row just inserted must exist"))
}

/// Map a result row (in canonical column order) to a [`QueuedOperation`].
fn row_to_op(row: &rusqlite::Row) -> rusqlite::Result<QueuedOperation> {
    Ok(QueuedOperation {
        id: row.get(0)?,
        operation_type: row.get(1)?,
        method: row.get(2)?,
        url: row.get(3)?,
        payload: row.get(4)?,
        status: row.get(5)?,
        error: row.get(6)?,
        position: row.get(7)?,
        created_at: row.get(8)?,
    })
}

const SELECT_COLUMNS: &str =
    "id, operation_type, method, url, payload, status, error, position, created_at";

/// Fetch a single operation by id.
pub fn get_operation(conn: &Connection, id: i64) -> rusqlite::Result<Option<QueuedOperation>> {
    let sql = format!("SELECT {SELECT_COLUMNS} FROM queue WHERE id = ?1");
    let mut stmt = conn.prepare(&sql)?;
    let mut rows = stmt.query_map(params![id], row_to_op)?;
    match rows.next() {
        Some(op) => Ok(Some(op?)),
        None => Ok(None),
    }
}

/// All still-actionable operations (pending or failed) in FIFO order.
/// Used by the management UI to view / reorder / cancel (Req 4.6).
pub fn list_active(conn: &Connection) -> rusqlite::Result<Vec<QueuedOperation>> {
    let sql = format!(
        "SELECT {SELECT_COLUMNS} FROM queue
         WHERE status IN ('pending', 'failed')
         ORDER BY position ASC, id ASC"
    );
    let mut stmt = conn.prepare(&sql)?;
    let ops = stmt
        .query_map([], row_to_op)?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    Ok(ops)
}

/// Pending operations only, in FIFO order — the replay set (Req 4.2).
pub fn list_pending(conn: &Connection) -> rusqlite::Result<Vec<QueuedOperation>> {
    let sql = format!(
        "SELECT {SELECT_COLUMNS} FROM queue
         WHERE status = 'pending'
         ORDER BY position ASC, id ASC"
    );
    let mut stmt = conn.prepare(&sql)?;
    let ops = stmt
        .query_map([], row_to_op)?
        .collect::<rusqlite::Result<Vec<_>>>()?;
    Ok(ops)
}

/// Number of pending operations — drives the header badge (Req 4.5).
pub fn pending_count(conn: &Connection) -> rusqlite::Result<u64> {
    conn.query_row(
        "SELECT COUNT(*) FROM queue WHERE status = 'pending'",
        [],
        |row| row.get(0),
    )
}

/// Cancel an operation before it is replayed (Req 4.6).
/// Only pending/failed operations can be cancelled; returns whether a row changed.
pub fn cancel(conn: &Connection, id: i64) -> rusqlite::Result<bool> {
    let changed = conn.execute(
        "UPDATE queue SET status = 'cancelled', error = NULL
         WHERE id = ?1 AND status IN ('pending', 'failed')",
        params![id],
    )?;
    Ok(changed > 0)
}

/// Record the outcome of a replay attempt (Req 4.3 / 4.4).
///
/// * success — remove the operation from the store.
/// * failure — mark it `failed` and store the error detail; it stays queued so
///   the user can inspect it and it does not block the remaining operations.
pub fn mark_result(
    conn: &Connection,
    id: i64,
    success: bool,
    error: Option<&str>,
) -> rusqlite::Result<bool> {
    let changed = if success {
        conn.execute("DELETE FROM queue WHERE id = ?1", params![id])?
    } else {
        conn.execute(
            "UPDATE queue SET status = 'failed', error = ?2 WHERE id = ?1",
            params![id, error],
        )?
    };
    Ok(changed > 0)
}

/// Reassign FIFO positions from an explicit, caller-provided ordering (Req 4.6).
///
/// `ordered_ids` lists operation ids in the desired replay order. Ids are
/// assigned positions `0..n` in the given sequence; ids not present are left
/// untouched (their relative order after the reordered set is preserved via the
/// `position` tiebreaker). The update runs in a single transaction so the queue
/// never observes a partial reorder.
pub fn reorder(conn: &mut Connection, ordered_ids: &[i64]) -> rusqlite::Result<()> {
    let tx = conn.transaction()?;
    for (index, id) in ordered_ids.iter().enumerate() {
        tx.execute(
            "UPDATE queue SET position = ?2 WHERE id = ?1",
            params![id, index as i64],
        )?;
    }
    tx.commit()
}

/// Open (and migrate) the on-disk queue database for the app.
fn open_db(app: &AppHandle) -> Connection {
    let app_dir = app
        .path()
        .app_data_dir()
        .expect("failed to resolve app data dir");
    std::fs::create_dir_all(&app_dir).ok();
    let db_path = app_dir.join("offline_queue.db");
    let conn = Connection::open(db_path).expect("failed to open offline queue database");
    create_schema(&conn).expect("failed to initialise offline queue schema");
    conn
}

/// Build the managed [`DbState`]; call once from `main.rs` `setup`.
pub fn init(app: &AppHandle) -> DbState {
    DbState(Mutex::new(open_db(app)))
}

/// Lock the managed connection, mapping poison errors to a string.
fn conn_guard(state: &State<DbState>) -> Result<std::sync::MutexGuard<'_, Connection>, String> {
    state
        .0
        .lock()
        .map_err(|_| "offline queue database lock poisoned".to_string())
}

// ── Tauri commands ─────────────────────────────────────────────────────────

/// Enqueue a write operation to be replayed when connectivity returns (Req 4.1).
#[tauri::command]
pub fn queue_operation(
    state: State<DbState>,
    operation_type: String,
    method: Option<String>,
    url: Option<String>,
    payload: Option<String>,
) -> Result<QueuedOperation, String> {
    if operation_type.trim().is_empty() {
        return Err("operation_type must not be empty".to_string());
    }
    let method = method.unwrap_or_else(|| "POST".to_string());
    let url = url.unwrap_or_default();
    let payload = payload.unwrap_or_default();
    let conn = conn_guard(&state)?;
    insert_operation(&conn, &operation_type, &method, &url, &payload).map_err(|e| e.to_string())
}

/// List all pending + failed operations for the management UI (Req 4.6).
#[tauri::command]
pub fn get_queued_operations(state: State<DbState>) -> Result<Vec<QueuedOperation>, String> {
    let conn = conn_guard(&state)?;
    list_active(&conn).map_err(|e| e.to_string())
}

/// List pending operations only, in FIFO replay order (Req 4.2).
#[tauri::command]
pub fn get_pending_operations(state: State<DbState>) -> Result<Vec<QueuedOperation>, String> {
    let conn = conn_guard(&state)?;
    list_pending(&conn).map_err(|e| e.to_string())
}

/// Pending operation count for the header badge (Req 4.5).
#[tauri::command]
pub fn get_queue_count(state: State<DbState>) -> Result<u64, String> {
    let conn = conn_guard(&state)?;
    pending_count(&conn).map_err(|e| e.to_string())
}

/// Cancel a queued operation before replay (Req 4.6).
#[tauri::command]
pub fn cancel_operation(state: State<DbState>, id: i64) -> Result<(), String> {
    let conn = conn_guard(&state)?;
    cancel(&conn, id).map_err(|e| e.to_string())?;
    Ok(())
}

/// Reorder the queue from an explicit id ordering (Req 4.6).
#[tauri::command]
pub fn reorder_queue(state: State<DbState>, ordered_ids: Vec<i64>) -> Result<(), String> {
    let mut conn = conn_guard(&state)?;
    reorder(&mut conn, &ordered_ids).map_err(|e| e.to_string())
}

/// Record a replay outcome: remove on success, mark failed on failure (Req 4.3 / 4.4).
#[tauri::command]
pub fn mark_operation_result(
    state: State<DbState>,
    id: i64,
    success: bool,
    error: Option<String>,
) -> Result<(), String> {
    let conn = conn_guard(&state)?;
    mark_result(&conn, id, success, error.as_deref()).map_err(|e| e.to_string())?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn mem_db() -> Connection {
        let conn = Connection::open_in_memory().unwrap();
        create_schema(&conn).unwrap();
        conn
    }

    fn enqueue(conn: &Connection, op_type: &str) -> QueuedOperation {
        insert_operation(conn, op_type, "POST", "/api/v1/test", "{}").unwrap()
    }

    #[test]
    fn insert_assigns_incrementing_fifo_positions() {
        let conn = mem_db();
        let a = enqueue(&conn, "run.trigger");
        let b = enqueue(&conn, "variable.update");
        let c = enqueue(&conn, "workspace.settings");

        assert_eq!(a.position, 0);
        assert_eq!(b.position, 1);
        assert_eq!(c.position, 2);
        assert_eq!(a.status, STATUS_PENDING);
    }

    #[test]
    fn pending_are_listed_in_fifo_order() {
        let conn = mem_db();
        enqueue(&conn, "first");
        enqueue(&conn, "second");
        enqueue(&conn, "third");

        let pending = list_pending(&conn).unwrap();
        let types: Vec<_> = pending.iter().map(|o| o.operation_type.as_str()).collect();
        assert_eq!(types, ["first", "second", "third"]);
    }

    #[test]
    fn pending_count_tracks_only_pending() {
        let conn = mem_db();
        let a = enqueue(&conn, "a");
        enqueue(&conn, "b");
        assert_eq!(pending_count(&conn).unwrap(), 2);

        // success removes it, cancel/fail take it out of "pending"
        mark_result(&conn, a.id, true, None).unwrap();
        assert_eq!(pending_count(&conn).unwrap(), 1);
    }

    #[test]
    fn success_removes_operation_from_store() {
        let conn = mem_db();
        let a = enqueue(&conn, "a");
        assert!(mark_result(&conn, a.id, true, None).unwrap());
        assert!(get_operation(&conn, a.id).unwrap().is_none());
    }

    #[test]
    fn failure_marks_failed_and_keeps_operation() {
        let conn = mem_db();
        let a = enqueue(&conn, "a");
        assert!(mark_result(&conn, a.id, false, Some("409 conflict")).unwrap());

        let stored = get_operation(&conn, a.id).unwrap().unwrap();
        assert_eq!(stored.status, STATUS_FAILED);
        assert_eq!(stored.error.as_deref(), Some("409 conflict"));
        // Failed operations are excluded from the replay (pending) set...
        assert_eq!(list_pending(&conn).unwrap().len(), 0);
        // ...but remain visible in the management list.
        assert_eq!(list_active(&conn).unwrap().len(), 1);
    }

    #[test]
    fn failed_operation_does_not_block_the_rest() {
        let conn = mem_db();
        let a = enqueue(&conn, "a");
        let b = enqueue(&conn, "b");
        let c = enqueue(&conn, "c");

        // Simulate a replay pass where the middle op fails.
        mark_result(&conn, a.id, true, None).unwrap();
        mark_result(&conn, b.id, false, Some("boom")).unwrap();
        mark_result(&conn, c.id, true, None).unwrap();

        // a and c removed; b remains as the only (failed) entry.
        let remaining = list_active(&conn).unwrap();
        assert_eq!(remaining.len(), 1);
        assert_eq!(remaining[0].id, b.id);
        assert_eq!(remaining[0].status, STATUS_FAILED);
        assert_eq!(pending_count(&conn).unwrap(), 0);
    }

    #[test]
    fn cancel_removes_from_replay_but_not_history() {
        let conn = mem_db();
        let a = enqueue(&conn, "a");
        assert!(cancel(&conn, a.id).unwrap());

        let stored = get_operation(&conn, a.id).unwrap().unwrap();
        assert_eq!(stored.status, STATUS_CANCELLED);
        assert_eq!(list_pending(&conn).unwrap().len(), 0);
        assert_eq!(list_active(&conn).unwrap().len(), 0);
    }

    #[test]
    fn cancel_unknown_id_reports_no_change() {
        let conn = mem_db();
        assert!(!cancel(&conn, 999).unwrap());
    }

    #[test]
    fn reorder_changes_replay_order() {
        let mut conn = mem_db();
        let a = enqueue(&conn, "a");
        let b = enqueue(&conn, "b");
        let c = enqueue(&conn, "c");

        // Move c to the front, then a, then b.
        reorder(&mut conn, &[c.id, a.id, b.id]).unwrap();

        let order: Vec<_> = list_pending(&conn)
            .unwrap()
            .iter()
            .map(|o| o.operation_type.clone())
            .collect();
        assert_eq!(order, ["c", "a", "b"]);
    }

    #[test]
    fn reorder_is_atomic_and_repeatable() {
        let mut conn = mem_db();
        let a = enqueue(&conn, "a");
        let b = enqueue(&conn, "b");

        reorder(&mut conn, &[b.id, a.id]).unwrap();
        reorder(&mut conn, &[a.id, b.id]).unwrap();

        let order: Vec<_> = list_pending(&conn)
            .unwrap()
            .iter()
            .map(|o| o.operation_type.clone())
            .collect();
        assert_eq!(order, ["a", "b"]);
    }
}

#[cfg(test)]
mod property_tests {
    //! Property-based tests for the offline queue.
    //!
    //! Feature: enterprise-platform-complete, Property 1: Offline Queue FIFO Replay Ordering
    use super::*;
    use proptest::prelude::*;

    fn mem_db() -> Connection {
        let conn = Connection::open_in_memory().unwrap();
        create_schema(&conn).unwrap();
        conn
    }

    /// Generate a non-empty sequence of `(operation_type, replay-succeeds?)`
    /// pairs. Each pair models one write operation captured while offline and
    /// the verdict its replay attempt will receive once connectivity returns.
    fn op_sequence() -> impl Strategy<Value = Vec<(String, bool)>> {
        prop::collection::vec(("[a-z]{1,8}\\.[a-z]{1,8}", any::<bool>()), 1..30usize)
    }

    proptest! {
        #![proptest_config(ProptestConfig::with_cases(256))]

        /// Property 1: Offline Queue FIFO Replay Ordering.
        ///
        /// Feature: enterprise-platform-complete, Property 1: Offline Queue FIFO Replay Ordering
        ///
        /// For any sequence of operations enqueued while offline, replay order
        /// matches insertion order (FIFO); each successful replay decreases the
        /// pending queue size by exactly one; and failed operations remain in
        /// the store without blocking processing of subsequent operations.
        ///
        /// **Validates: Requirements 4.2, 4.3, 4.4**
        #[test]
        fn fifo_replay_ordering(seq in op_sequence()) {
            let conn = mem_db();

            // Enqueue the whole random sequence, remembering insertion order.
            let mut inserted_ids: Vec<i64> = Vec::with_capacity(seq.len());
            for (i, (op_type, _succeeds)) in seq.iter().enumerate() {
                let url = format!("/api/v1/{op_type}/{i}");
                let op = insert_operation(&conn, op_type, "POST", &url, "{}").unwrap();
                inserted_ids.push(op.id);
            }

            // (Req 4.2) The pending replay set is exposed in FIFO / insertion order.
            let pending_ids: Vec<i64> =
                list_pending(&conn).unwrap().iter().map(|o| o.id).collect();
            prop_assert_eq!(&pending_ids, &inserted_ids);

            // Replay in FIFO order, applying each op's success/failure verdict.
            let mut processed_ids: Vec<i64> = Vec::with_capacity(seq.len());
            let mut expected_remaining_failed: Vec<i64> = Vec::new();

            for (idx, (_op_type, succeeds)) in seq.iter().enumerate() {
                let id = inserted_ids[idx];

                // (Req 4.2 / 4.4) FIFO during replay: the head of the pending set
                // is always the next un-processed op in insertion order — earlier
                // failures do not reorder or block the operations that follow.
                let head = list_pending(&conn).unwrap().into_iter().next().map(|o| o.id);
                prop_assert_eq!(head, Some(id));

                let count_before = pending_count(&conn).unwrap();
                let changed = mark_result(&conn, id, *succeeds, Some("replay error")).unwrap();
                prop_assert!(changed);
                let count_after = pending_count(&conn).unwrap();

                // (Req 4.3 / 4.4) Processing an op removes it from the pending set
                // exactly once, so the pending count drops by precisely one.
                prop_assert_eq!(count_after + 1, count_before);

                processed_ids.push(id);

                if *succeeds {
                    // (Req 4.3) Success removes the operation from the store entirely.
                    prop_assert!(get_operation(&conn, id).unwrap().is_none());
                } else {
                    // (Req 4.4) Failure keeps it in the store, marked failed.
                    let stored = get_operation(&conn, id).unwrap();
                    prop_assert!(stored.is_some());
                    prop_assert_eq!(stored.unwrap().status, STATUS_FAILED.to_string());
                    expected_remaining_failed.push(id);
                }
            }

            // (a) Processing order matched the original insertion order (FIFO).
            prop_assert_eq!(&processed_ids, &inserted_ids);

            // (c) Failed operations did not block the rest: every op was processed,
            // nothing pending remains, and exactly the failed ops stay in the store
            // in their original FIFO order.
            prop_assert_eq!(pending_count(&conn).unwrap(), 0);
            let remaining_ids: Vec<i64> =
                list_active(&conn).unwrap().iter().map(|o| o.id).collect();
            prop_assert_eq!(&remaining_ids, &expected_remaining_failed);
        }
    }
}
