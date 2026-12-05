//! Starts the .NET API (`littleledger-server`) as a sidecar, hands its port and one-time
//! token to the webview, and shuts it down gracefully when the app exits.

use std::sync::Mutex;
use std::time::Duration;

use serde::{Deserialize, Serialize};
use tauri::{AppHandle, Manager, State};
use tauri_plugin_shell::process::{CommandChild, CommandEvent};
use tauri_plugin_shell::ShellExt;
use tokio::sync::watch;

/// Must match `SidecarOptions.ReadyPrefix` in LittleLedger.Api.
const READY_PREFIX: &str = "LITTLELEDGER_READY ";
/// Must match `SidecarOptions.ShutdownCommand`.
const SHUTDOWN_COMMAND: &[u8] = b"shutdown\n";
const STARTUP_TIMEOUT: Duration = Duration::from_secs(30);
const SHUTDOWN_GRACE: Duration = Duration::from_secs(5);

#[derive(Clone, Debug, Serialize, Deserialize, PartialEq, Eq)]
pub struct ApiEndpoint {
    #[serde(rename = "baseUrl", default)]
    pub base_url: String,
    pub port: u16,
    pub token: String,
}

#[derive(Clone, Debug)]
pub enum SidecarStatus {
    Starting,
    Ready(ApiEndpoint),
    Failed(String),
}

pub struct SidecarState {
    status: watch::Sender<SidecarStatus>,
    child: Mutex<Option<CommandChild>>,
    terminated: Mutex<Option<std::sync::mpsc::Receiver<()>>>,
}

impl SidecarState {
    pub fn new() -> Self {
        let (status, _) = watch::channel(SidecarStatus::Starting);
        Self {
            status,
            child: Mutex::new(None),
            terminated: Mutex::new(None),
        }
    }
}

/// Parses the ready line written by the API to stdout.
pub fn parse_ready_line(line: &str) -> Option<ApiEndpoint> {
    let json = line.trim().strip_prefix(READY_PREFIX)?;
    let mut endpoint: ApiEndpoint = serde_json::from_str(json).ok()?;
    endpoint.base_url = format!("http://127.0.0.1:{}", endpoint.port);
    Some(endpoint)
}

pub fn spawn(app: &AppHandle) -> Result<(), String> {
    let state = app.state::<SidecarState>();
    let command = app
        .shell()
        .sidecar("littleledger-server")
        .map_err(|e| format!("找不到 API 程式：{e}"))?
        .args(["--sidecar"]);
    let (mut rx, child) = command.spawn().map_err(|e| format!("無法啟動 API：{e}"))?;
    *state.child.lock().unwrap() = Some(child);

    let (term_tx, term_rx) = std::sync::mpsc::channel();
    *state.terminated.lock().unwrap() = Some(term_rx);

    let status = state.status.clone();
    tauri::async_runtime::spawn(async move {
        while let Some(event) = rx.recv().await {
            match event {
                // The shell plugin delivers stdout line by line (without the newline).
                CommandEvent::Stdout(bytes) => {
                    let text = String::from_utf8_lossy(&bytes);
                    for line in text.lines() {
                        if let Some(endpoint) = parse_ready_line(line) {
                            status.send_replace(SidecarStatus::Ready(endpoint));
                        }
                    }
                }
                CommandEvent::Stderr(bytes) => {
                    eprintln!("[api] {}", String::from_utf8_lossy(&bytes));
                }
                CommandEvent::Error(err) => eprintln!("[api] error: {err}"),
                CommandEvent::Terminated(payload) => {
                    eprintln!("[api] terminated: {:?}", payload.code);
                    status.send_if_modified(|s| {
                        if matches!(s, SidecarStatus::Starting) {
                            *s = SidecarStatus::Failed("API 啟動失敗，程式已結束。".into());
                            true
                        } else {
                            false
                        }
                    });
                    let _ = term_tx.send(());
                    break;
                }
                _ => {}
            }
        }
    });

    let status = state.status.clone();
    tauri::async_runtime::spawn(async move {
        tokio::time::sleep(STARTUP_TIMEOUT).await;
        status.send_if_modified(|s| {
            if matches!(s, SidecarStatus::Starting) {
                *s = SidecarStatus::Failed("API 啟動逾時。".into());
                true
            } else {
                false
            }
        });
    });

    Ok(())
}

pub fn mark_failed(app: &AppHandle, reason: String) {
    app.state::<SidecarState>()
        .status
        .send_replace(SidecarStatus::Failed(reason));
}

/// Asks the API to stop (it finishes pending writes first) and kills it if it does not exit in time.
pub fn shutdown(app: &AppHandle) {
    let state = app.state::<SidecarState>();
    let Some(mut child) = state.child.lock().unwrap().take() else {
        return;
    };
    let _ = child.write(SHUTDOWN_COMMAND);
    let exited = state
        .terminated
        .lock()
        .unwrap()
        .take()
        .map(|rx| rx.recv_timeout(SHUTDOWN_GRACE).is_ok())
        .unwrap_or(false);
    if !exited {
        let _ = child.kill();
    }
}

/// Resolves once the API is listening; the webview calls this before its first request.
#[tauri::command]
pub async fn api_endpoint(state: State<'_, SidecarState>) -> Result<ApiEndpoint, String> {
    let mut rx = state.status.subscribe();
    loop {
        match rx.borrow_and_update().clone() {
            SidecarStatus::Ready(endpoint) => return Ok(endpoint),
            SidecarStatus::Failed(reason) => return Err(reason),
            SidecarStatus::Starting => {}
        }
        rx.changed()
            .await
            .map_err(|_| "API 狀態不明。".to_string())?;
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_ready_line() {
        let e =
            parse_ready_line("LITTLELEDGER_READY {\"port\":51234,\"token\":\"abc\"}\r\n").unwrap();
        assert_eq!(e.port, 51234);
        assert_eq!(e.token, "abc");
        assert_eq!(e.base_url, "http://127.0.0.1:51234");
    }

    #[test]
    fn ignores_other_lines() {
        assert!(parse_ready_line("info: something").is_none());
        assert!(parse_ready_line("LITTLELEDGER_READY not-json").is_none());
    }
}
