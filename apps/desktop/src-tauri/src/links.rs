//! Fixed external pages the app may open in the default browser. The frontend can only ask for these
//! by name, never pass a URL, so a compromised page cannot open arbitrary links.

use tauri::AppHandle;
use tauri_plugin_opener::OpenerExt;

/// Google 表單：問題回報、意見回饋與詢問 (owner: the publisher; responses go to a linked sheet).
pub const FEEDBACK_FORM: &str =
    "https://docs.google.com/forms/d/e/1FAIpQLSd8YC5sOm7AWvikAImnzg4hoWjhX6GI80rgCvMMZJ3CzCuNJg/viewform";

#[tauri::command]
pub fn open_feedback_form(app: AppHandle) -> Result<(), String> {
    app.opener()
        .open_url(FEEDBACK_FORM, None::<&str>)
        .map_err(|e| format!("無法開啟瀏覽器：{e}"))
}
