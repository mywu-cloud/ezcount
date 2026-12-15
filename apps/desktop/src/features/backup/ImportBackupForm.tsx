import { useId, useState } from "react";
import { ApiError } from "../../api/http";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import "./backup.css";

interface Props<T> {
  /** POST endpoint that takes multipart `file` and `password`. */
  url: string;
  submitLabel: string;
  onDone(data: T): void;
}

/**
 * Picks a .llbak file and its backup password and uploads both. Used by 備份與還原 (從檔案還原) and
 * by the setup wizard on a new computer. The server checks the password by decrypting the file.
 */
export function ImportBackupForm<T>({ url, submitLabel, onDone }: Props<T>) {
  const { call } = useSession();
  const ids = useId();
  const [file, setFile] = useState<File | null>(null);
  const [password, setPassword] = useState("");
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const submit = async () => {
    const e: Record<string, string> = {};
    if (!file) e.file = "請選擇備份檔（.llbak）。";
    if (!password) e.password = "請輸入建立這份備份時的備份密碼。";
    setErrors(e);
    setMessage(null);
    if (Object.keys(e).length) return;
    const form = new FormData();
    form.append("file", file!);
    form.append("password", password);
    setBusy(true);
    try {
      const { data } = await call<T>(url, { form });
      setPassword("");
      onDone(data);
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])));
      } else {
        setMessage(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <div
      className="backup-password"
      role="group"
      aria-label="從備份檔還原"
      onKeyDown={(e) => {
        if (e.key === "Enter" && (e.target as HTMLElement).tagName === "INPUT") {
          e.preventDefault();
          void submit();
        }
      }}
    >
      {message && <Notice tone="danger">{message}</Notice>}
      <label htmlFor={`${ids}-file`}>備份檔（.llbak）</label>
      <input
        id={`${ids}-file`}
        className="input"
        type="file"
        accept=".llbak"
        aria-invalid={!!errors.file}
        onChange={(e) => setFile(e.target.files?.[0] ?? null)}
      />
      {errors.file && <p className="field-error" role="alert">{errors.file}</p>}
      <label htmlFor={`${ids}-pw`}>建立這份備份時的備份密碼</label>
      <input
        id={`${ids}-pw`}
        className="input"
        type="password"
        autoComplete="off"
        aria-invalid={!!errors.password}
        value={password}
        onChange={(e) => setPassword(e.target.value)}
      />
      {errors.password && <p className="field-error" role="alert">{errors.password}</p>}
      <div className="backup-actions">
        <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void submit()}>
          {busy ? "檢查中…" : submitLabel}
        </button>
      </div>
    </div>
  );
}
