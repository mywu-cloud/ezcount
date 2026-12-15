mod links;
mod sidecar;

use tauri::RunEvent;

#[cfg_attr(mobile, tauri::mobile_entry_point)]
pub fn run() {
    let app = tauri::Builder::default()
        .plugin(tauri_plugin_shell::init())
        .plugin(tauri_plugin_opener::init())
        .manage(sidecar::SidecarState::new())
        .invoke_handler(tauri::generate_handler![sidecar::api_endpoint, links::open_feedback_form])
        .setup(|app| {
            if let Err(reason) = sidecar::spawn(app.handle()) {
                eprintln!("{reason}");
                sidecar::mark_failed(app.handle(), reason);
            }
            Ok(())
        })
        .build(tauri::generate_context!())
        .expect("error while building LittleLedger");

    app.run(|handle, event| {
        if let RunEvent::Exit = event {
            sidecar::shutdown(handle);
        }
    });
}
