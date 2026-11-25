mod connectivity;
mod credentials;
mod filesystem;
mod offline_queue;
mod settings;
mod tray;
mod updater;

use tauri::Manager;

fn main() {
    tauri::Builder::default()
        .plugin(tauri_plugin_notification::init())
        .plugin(tauri_plugin_shell::init())
        .plugin(tauri_plugin_dialog::init())
        .setup(|app| {
            tray::create_tray(app.handle())?;
            // Register the SQLite-backed offline queue connection as managed state.
            app.manage(offline_queue::init(app.handle()));
            Ok(())
        })
        .invoke_handler(tauri::generate_handler![
            credentials::store_credential,
            credentials::get_credential,
            credentials::delete_credential,
            offline_queue::queue_operation,
            offline_queue::get_queued_operations,
            offline_queue::get_pending_operations,
            offline_queue::get_queue_count,
            offline_queue::cancel_operation,
            offline_queue::reorder_queue,
            offline_queue::mark_operation_result,
            connectivity::check_connectivity,
            filesystem::pick_directory,
            filesystem::scan_tf_files,
            filesystem::scan_terraform_project,
            filesystem::read_tf_file,
            filesystem::read_project_files,
            filesystem::validate_locally,
            updater::check_for_update,
            updater::download_update,
            settings::get_api_url,
            settings::set_api_url,
        ])
        .run(tauri::generate_context!())
        .expect("error while running tauri application");
}
