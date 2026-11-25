use serde::Serialize;

#[derive(Debug, Serialize)]
pub struct UpdateInfo {
    pub available: bool,
    pub version: Option<String>,
}

#[tauri::command]
pub async fn check_for_update() -> Result<UpdateInfo, String> {
    // Tauri v2 updater is configured via tauri.conf.json plugins.updater
    // This command provides a manual trigger point for the frontend
    Ok(UpdateInfo {
        available: false,
        version: None,
    })
}

#[tauri::command]
pub async fn download_update() -> Result<(), String> {
    // In production, this would trigger the Tauri updater download flow
    // The actual updater is handled by Tauri's built-in updater plugin
    Ok(())
}
