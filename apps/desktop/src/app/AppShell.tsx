import { PRODUCT_NAME } from "./product";
import "./AppShell.css";

/**
 * Empty application frame (docs/05-ui-spec.md「外框」): top bar, side menu,
 * work area and status bar. Content arrives with later tasks.
 */
export function AppShell() {
  return (
    <div className="shell">
      <header className="shell-topbar">
        <span className="shell-logo">{PRODUCT_NAME}</span>
      </header>
      <nav className="shell-sidebar" aria-label="主選單" />
      <main className="shell-main">
        <h1 className="shell-title">歡迎使用{PRODUCT_NAME}</h1>
      </main>
      <footer className="shell-statusbar" role="status">
        <span>單機模式</span>
      </footer>
    </div>
  );
}
