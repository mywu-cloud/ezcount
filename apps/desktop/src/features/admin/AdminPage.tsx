import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from "react";
import { ApiError } from "../../api/http";
import type { Company, Role } from "../../api/types";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { AuditTab } from "./AuditTab";
import { RolesTab } from "./RolesTab";
import { UsersTab } from "./UsersTab";
import "../journal/journal.css";
import "../backup/backup.css";
import "./admin.css";

const TABS = [
  { id: "users", label: "使用者" },
  { id: "roles", label: "角色與權限" },
  { id: "logins", label: "登入紀錄" },
  { id: "audit", label: "稽核日誌" },
] as const;

type TabId = (typeof TABS)[number]["id"];

/** 使用者與權限 (05-ui-spec): 頁籤 使用者、角色與權限、登入紀錄、稽核日誌. 系統管理員 only (system.update / system.view). */
export function AdminPage({ company }: { company: Company }) {
  const { call } = useSession();
  const [tab, setTab] = useState<TabId>("users");
  const [roles, setRoles] = useState<Role[] | null>(null);
  const [error, setError] = useState<string | null>(null);
  const tabRefs = useRef<Record<string, HTMLButtonElement | null>>({});

  const loadRoles = useCallback(() => {
    call<Role[]>("/roles").then(
      ({ data }) => setRoles(data),
      (err) =>
        setError(
          err instanceof ApiError && err.status === 403
            ? "只有系統管理員可以管理使用者與權限，請洽貴公司的系統管理員。"
            : err instanceof ApiError
              ? `${err.title}：${err.detail}`
              : String(err),
        ),
    );
  }, [call]);
  useEffect(() => loadRoles(), [loadRoles]);

  // Arrow keys move between tabs (WAI-ARIA tabs pattern).
  const onKey = (e: KeyboardEvent) => {
    const i = TABS.findIndex((t) => t.id === tab);
    const step = e.key === "ArrowRight" ? 1 : e.key === "ArrowLeft" ? -1 : 0;
    if (!step) return;
    e.preventDefault();
    const next = TABS[(i + step + TABS.length) % TABS.length].id;
    setTab(next);
    tabRefs.current[next]?.focus();
  };

  return (
    <div className="ar-page admin-page">
      <h1 className="shell-title">使用者與權限</h1>
      {error && <Notice tone="warning">{error}</Notice>}
      {roles && (
        <>
          <div role="tablist" aria-label="使用者與權限" className="admin-tabs" onKeyDown={onKey}>
            {TABS.map((t) => (
              <button
                key={t.id}
                ref={(el) => {
                  tabRefs.current[t.id] = el;
                }}
                type="button"
                role="tab"
                id={`admin-tab-${t.id}`}
                aria-selected={tab === t.id}
                aria-controls={`admin-panel-${t.id}`}
                tabIndex={tab === t.id ? 0 : -1}
                className="admin-tab-button"
                onClick={() => setTab(t.id)}
              >
                {t.label}
              </button>
            ))}
          </div>
          <div role="tabpanel" id={`admin-panel-${tab}`} aria-labelledby={`admin-tab-${tab}`}>
            {tab === "users" && <UsersTab company={company} roles={roles} />}
            {tab === "roles" && <RolesTab company={company} roles={roles} onRolesChanged={loadRoles} />}
            {tab === "logins" && <AuditTab key="login" mode="login" />}
            {tab === "audit" && <AuditTab key="all" mode="all" />}
          </div>
        </>
      )}
    </div>
  );
}
