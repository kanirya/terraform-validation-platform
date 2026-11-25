import { invoke } from "@tauri-apps/api/core";

/**
 * TypeScript bridge wrapper for native connectivity detection.
 *
 * Delegates to the Rust command in `src-tauri/src/connectivity.rs`, which probes
 * the configured API backend with a short TCP connect. Backs the header
 * connectivity indicator (Requirement 1.5) and the "connectivity restored"
 * trigger for offline queue replay (Requirement 4.2).
 */

/** Returns `true` when the configured API backend is currently reachable. */
export async function getConnectivityStatus(): Promise<boolean> {
  return invoke("check_connectivity");
}
