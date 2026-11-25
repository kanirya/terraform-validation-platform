//! OS-native credential store integration.
//!
//! Stores the platform JWT (and any other named secrets) in the operating
//! system's secure credential store via the cross-platform `keyring` crate:
//!   - Windows: Windows Credential Manager
//!   - macOS:   Keychain
//!   - Linux:   Secret Service (libsecret / GNOME Keyring / KWallet)
//!
//! Implements Requirement 1.3: securely persist the JWT token in the
//! OS-native credential store.

use keyring::{Entry, Error as KeyringError};

/// Namespace under which all secrets for this application are stored.
const SERVICE_NAME: &str = "tfvp-desktop";

/// Build a keyring entry for the given key, normalising errors into strings
/// suitable for returning across the Tauri command boundary.
fn entry_for(key: &str) -> Result<Entry, String> {
    if key.trim().is_empty() {
        return Err("Credential key must not be empty".to_string());
    }
    Entry::new(SERVICE_NAME, key).map_err(|e| format!("Failed to open credential store: {e}"))
}

/// Store a secret (e.g. the JWT) in the OS-native credential store.
///
/// Overwrites any existing value for the same key.
#[tauri::command]
pub fn store_credential(key: String, value: String) -> Result<(), String> {
    if value.is_empty() {
        return Err("Credential value must not be empty".to_string());
    }
    let entry = entry_for(&key)?;
    entry
        .set_password(&value)
        .map_err(|e| format!("Failed to store credential: {e}"))
}

/// Retrieve a secret from the OS-native credential store.
///
/// Returns `Ok(None)` when no credential exists for the key (rather than an
/// error), matching the frontend bridge contract `Promise<string | null>`.
#[tauri::command]
pub fn get_credential(key: String) -> Result<Option<String>, String> {
    let entry = entry_for(&key)?;
    match entry.get_password() {
        Ok(value) => Ok(Some(value)),
        Err(KeyringError::NoEntry) => Ok(None),
        Err(e) => Err(format!("Failed to read credential: {e}")),
    }
}

/// Delete a secret from the OS-native credential store.
///
/// Deleting a non-existent credential is treated as success (idempotent).
#[tauri::command]
pub fn delete_credential(key: String) -> Result<(), String> {
    let entry = entry_for(&key)?;
    match entry.delete_credential() {
        Ok(()) => Ok(()),
        Err(KeyringError::NoEntry) => Ok(()),
        Err(e) => Err(format!("Failed to delete credential: {e}")),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn store_rejects_empty_key() {
        let result = store_credential(String::new(), "token".to_string());
        assert!(result.is_err());
    }

    #[test]
    fn store_rejects_whitespace_key() {
        let result = store_credential("   ".to_string(), "token".to_string());
        assert!(result.is_err());
    }

    #[test]
    fn store_rejects_empty_value() {
        let result = store_credential("jwt".to_string(), String::new());
        assert!(result.is_err());
    }

    #[test]
    fn get_rejects_empty_key() {
        let result = get_credential(String::new());
        assert!(result.is_err());
    }

    #[test]
    fn delete_rejects_empty_key() {
        let result = delete_credential(String::new());
        assert!(result.is_err());
    }

    // Round-trip test against the real OS credential store. Ignored by default
    // because CI environments frequently lack a Secret Service / keychain.
    #[test]
    #[ignore]
    fn store_get_delete_round_trip() {
        let key = "test-jwt-roundtrip";
        let value = "header.payload.signature";

        store_credential(key.to_string(), value.to_string()).expect("store should succeed");

        let fetched = get_credential(key.to_string()).expect("get should succeed");
        assert_eq!(fetched, Some(value.to_string()));

        delete_credential(key.to_string()).expect("delete should succeed");

        let after_delete = get_credential(key.to_string()).expect("get should succeed");
        assert_eq!(after_delete, None);
    }

    #[test]
    #[ignore]
    fn delete_missing_is_idempotent() {
        let result = delete_credential("definitely-does-not-exist-xyz".to_string());
        assert!(result.is_ok());
    }
}
