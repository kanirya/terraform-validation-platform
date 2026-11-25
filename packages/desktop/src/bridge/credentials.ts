import { invoke } from "@tauri-apps/api/core";

/**
 * TypeScript bridge wrappers for the OS-native credential store.
 *
 * These delegate to the Rust Tauri commands in `src-tauri/src/credentials.rs`,
 * which persist secrets in the platform credential store (Windows Credential
 * Manager, macOS Keychain, or Linux Secret Service).
 *
 * Implements Requirement 1.3: securely store the JWT token.
 */

/** The credential key under which the platform JWT is stored. */
export const JWT_CREDENTIAL_KEY = "jwt";

/**
 * Store a secret in the OS-native credential store, overwriting any existing
 * value for the same key.
 */
export async function storeCredential(key: string, value: string): Promise<void> {
  await invoke("store_credential", { key, value });
}

/**
 * Retrieve a secret from the OS-native credential store.
 * Resolves to `null` when no credential exists for the given key.
 */
export async function getCredential(key: string): Promise<string | null> {
  return invoke<string | null>("get_credential", { key });
}

/**
 * Delete a secret from the OS-native credential store. Deleting a key that
 * does not exist resolves successfully (idempotent).
 */
export async function deleteCredential(key: string): Promise<void> {
  await invoke("delete_credential", { key });
}

/** Convenience helper: persist the platform JWT token. */
export async function storeJwt(token: string): Promise<void> {
  await storeCredential(JWT_CREDENTIAL_KEY, token);
}

/** Convenience helper: read the platform JWT token, or `null` if not stored. */
export async function getJwt(): Promise<string | null> {
  return getCredential(JWT_CREDENTIAL_KEY);
}

/** Convenience helper: clear the stored platform JWT token (e.g. on logout). */
export async function clearJwt(): Promise<void> {
  await deleteCredential(JWT_CREDENTIAL_KEY);
}
