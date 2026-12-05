import { useApiHealth } from "../api/useApiHealth";
import { PRODUCT_NAME } from "./product";
import "./AppShell.css";

/**
 * Empty application frame (docs/05-ui-spec.md「外框」): top bar, side menu,
 * work area and status bar. Content arrives with later tasks.
 */
export function AppShell() {
  const api = useApiHealth();

  return (
    <div className="shell">
      <header className="shell-topbar">
        <span className="shell-logo">{PRODUCT_NAME}</span>
      </header>
      <nav className="shell-sidebar" aria-label="主選單" />
      <main className="shell-main">
        <h1 className="shell-title">歡迎使用{PRODUCT_NAME}</h1>
      </main>
      <footer className="shell-statusbar">
        <span
          className="shell-connection"
          role="status"
          data-state={api.state}
          title={api.state === "offline" ? api.reason : undefined}
        >
          <span className="shell-dot" aria-hidden="true" />
          {api.state === "online" && "已連線"}
          {api.state === "connecting" && "連線中…"}
          {api.state === "offline" && "主機未連線"}
        </span>
        <span>單機模式</span>
      </footer>
    </div>
  );
}
