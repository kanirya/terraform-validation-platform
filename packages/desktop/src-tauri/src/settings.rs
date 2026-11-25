use serde::{Deserialize, Serialize};
use std::fs;
use tauri::{AppHandle, Manager};

/// Default .NET API backend URL used when the user has not configured one.
/// Matches the frontend's default `VITE_API_BASE_URL` (see packages/frontend/src/api/http.ts).
const DEFAULT_API_URL: &str = "http://localhost:5000";

const SETTINGS_FILE: &str = "settings.json";

#[derive(Debug, Serialize, Deserialize)]
pub struct AppSettings {
    /// The .NET API backend URL the desktop app connects to (Requirement 1.2, 1.4).
    pub api_url: String,
}

impl Default for AppSettings {
    fn default() -> Self {
        AppSettings {
            api_url: DEFAULT_API_URL.to_string(),
        }
    }
}

fn settings_path(app: &AppHandle) -> Result<std::path::PathBuf, String> {
    let dir = app.path().app_config_dir().map_err(|e| e.to_string())?;
    fs::create_dir_all(&dir).map_err(|e| e.to_string())?;
    Ok(dir.join(SETTINGS_FILE))
}

fn load_settings(app: &AppHandle) -> AppSettings {
    let Ok(path) = settings_path(app) else {
        return AppSettings::default();
    };
    match fs::read_to_string(&path) {
        Ok(contents) => serde_json::from_str(&contents).unwrap_or_default(),
        Err(_) => AppSettings::default(),
    }
}

fn save_settings(app: &AppHandle, settings: &AppSettings) -> Result<(), String> {
    let path = settings_path(app)?;
    let json = serde_json::to_string_pretty(settings).map_err(|e| e.to_string())?;
    fs::write(&path, json).map_err(|e| e.to_string())
}

/// Returns the currently configured API backend URL, falling back to the default.
#[tauri::command]
pub fn get_api_url(app: AppHandle) -> Result<String, String> {
    Ok(load_settings(&app).api_url)
}

/// Persists the API backend URL chosen by the user in the settings panel (Requirement 1.4).
#[tauri::command]
pub fn set_api_url(app: AppHandle, url: String) -> Result<(), String> {
    let trimmed = url.trim();
    if trimmed.is_empty() {
        return Err("API URL must not be empty".to_string());
    }
    if !(trimmed.starts_with("http://") || trimmed.starts_with("https://")) {
        return Err("API URL must start with http:// or https://".to_string());
    }
    let settings = AppSettings {
        api_url: trimmed.to_string(),
    };
    save_settings(&app, &settings)
}
