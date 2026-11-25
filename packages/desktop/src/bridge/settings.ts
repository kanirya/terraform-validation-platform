import { invoke } from "@tauri-apps/api/core";

/**
 * Returns the configured .NET API backend URL (Requirement 1.2).
 * Falls back to the desktop default when nothing has been set yet.
 */
export async function getApiUrl(): Promise<string> {
  return invoke("get_api_url");
}

/**
 * Persists the API backend URL chosen by the user in the settings panel (Requirement 1.4).
 */
export async function setApiUrl(url: string): Promise<void> {
  return invoke("set_api_url", { url });
}
