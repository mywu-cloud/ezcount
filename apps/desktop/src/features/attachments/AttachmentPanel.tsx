import { useCallback, useEffect, useRef, useState } from "react";
import { ApiError } from "../../api/http";
import type { Attachment } from "../../api/types";
import { saveBlob } from "../../lib/download";
import { formatRocDateTime } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { ACCEPT, MAX_PER_RECORD, checkFile, formatSize, previewKind } from "./model";
import "./attachments.css";

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

interface PreviewProps {
  /** The attachment's download URL (without ?inline). */
  url: string;
  attachment: Attachment;
  onClose: () => void;
}

/** Shows an image or PDF from the API (inline), or offers a download for HEIC. */
export function AttachmentPreview({ url, attachment, onClose }: PreviewProps) {
  const { call } = useSession();
  const [src, setSrc] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);
  const kind = previewKind(attachment.mime);

  useEffect(() => {
    if (kind === "none") return;
    let objectUrl: string | null = null;
    let cancelled = false;
    call<Blob>(`${url}?inline=true`, { asBlob: true }).then(
      ({ data }) => {
        if (cancelled) return;
        objectUrl = URL.createObjectURL(data);
        setSrc(objectUrl);
      },
      (err) => !cancelled && setError(describe(err)),
    );
    return () => {
      cancelled = true;
      if (objectUrl) URL.revokeObjectURL(objectUrl);
    };
  }, [call, url, kind]);

  const download = async () => {
    try {
      const { data } = await call<Blob>(url, { asBlob: true });
      saveBlob(data, attachment.fileName);
    } catch (err) {
      setError(describe(err));
    }
  };

  return (
    <section className="att-preview" aria-label={`預覽：${attachment.fileName}`}>
      <div className="att-preview-head">
        <span className="att-preview-name">{attachment.fileName}</span>
        <span className="shell-spacer" />
        <button type="button" className="btn btn-secondary" onClick={() => void download()}>下載</button>
        <button type="button" className="btn btn-link" onClick={onClose}>關閉預覽</button>
      </div>
      {error && <Notice tone="danger">{error}</Notice>}
      {kind === "none" && <p className="shell-empty">這種格式無法在這裡預覽，請下載後開啟。</p>}
      {kind === "image" && src && <img className="att-preview-image" src={src} alt={attachment.fileName} />}
      {kind === "pdf" && src && <iframe className="att-preview-pdf" src={src} title={attachment.fileName} />}
    </section>
  );
}

interface PanelProps {
  /** e.g. /companies/{cid}/journal-entries/{id}/attachments */
  baseUrl: string;
  /** Void records and records in a closed month take no new files (the API checks too). */
  canUpload: boolean;
}

/**
 * 附件 (B10) for a saved record: list, upload by choosing or dropping files, preview and download.
 * The API stores each distinct file once and returns the existing attachment when the same file is
 * added to the same record again.
 */
export function AttachmentPanel({ baseUrl, canUpload }: PanelProps) {
  const { call } = useSession();
  const [items, setItems] = useState<Attachment[]>([]);
  const [message, setMessage] = useState<{ tone: "info" | "warning" | "danger"; text: string } | null>(null);
  const [preview, setPreview] = useState<Attachment | null>(null);
  const [busy, setBusy] = useState(false);
  const [dragging, setDragging] = useState(false);
  const input = useRef<HTMLInputElement>(null);

  const load = useCallback(() => {
    call<Attachment[]>(baseUrl).then(({ data }) => setItems(data), (err) => setMessage({ tone: "danger", text: describe(err) }));
  }, [call, baseUrl]);

  useEffect(() => load(), [load]);

  const upload = async (files: FileList | File[] | null) => {
    if (!files || files.length === 0) return;
    setBusy(true);
    const problems: string[] = [];
    const known = new Set(items.map((a) => a.id));
    let duplicates = 0;
    for (const f of Array.from(files)) {
      const problem = checkFile(f);
      if (problem) {
        problems.push(problem);
        continue;
      }
      const form = new FormData();
      form.append("file", f, f.name);
      try {
        const { data } = await call<Attachment>(baseUrl, { form });
        if (known.has(data.id)) duplicates++;
        known.add(data.id);
      } catch (err) {
        problems.push(`「${f.name}」：${describe(err)}`);
      }
    }
    setBusy(false);
    load();
    if (problems.length > 0) setMessage({ tone: "danger", text: problems.join(" ") });
    else if (duplicates > 0) setMessage({ tone: "info", text: "相同的檔案已經在這筆記錄的附件裡，沒有重複加入。" });
    else setMessage(null);
  };

  const full = items.length >= MAX_PER_RECORD;

  return (
    <section className="att-panel" aria-labelledby={`${baseUrl}-title`}>
      <h2 id={`${baseUrl}-title`} className="att-title">附件（{items.length}／{MAX_PER_RECORD}）</h2>
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      {items.length === 0 ? (
        <p className="shell-empty">還沒有附件。{canUpload ? "可以加上發票、收據照片或 PDF。" : ""}</p>
      ) : (
        <ul className="att-list">
          {items.map((a) => (
            <li key={a.id} className="att-item">
              <button type="button" className="btn btn-link" aria-pressed={preview?.id === a.id} onClick={() => setPreview(preview?.id === a.id ? null : a)}>
                {a.fileName}
              </button>
              <span className="att-meta">{formatSize(a.size)}・{formatRocDateTime(a.uploadedAt)}</span>
            </li>
          ))}
        </ul>
      )}
      {preview && <AttachmentPreview url={`${baseUrl}/${preview.id}`} attachment={preview} onClose={() => setPreview(null)} />}
      {canUpload && !full && (
        <div
          className="att-drop"
          data-dragging={dragging || undefined}
          onDragOver={(e) => {
            e.preventDefault();
            setDragging(true);
          }}
          onDragLeave={() => setDragging(false)}
          onDrop={(e) => {
            e.preventDefault();
            setDragging(false);
            void upload(e.dataTransfer.files);
          }}
        >
          <span>把收據照片或 PDF 拖到這裡，或</span>
          <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => input.current?.click()}>
            {busy ? "上傳中…" : "選擇檔案"}
          </button>
          <input
            ref={input}
            type="file"
            accept={ACCEPT}
            multiple
            hidden
            aria-label="上傳附件"
            onChange={(e) => {
              void upload(e.target.files ? Array.from(e.target.files) : null);
              e.target.value = "";
            }}
          />
        </div>
      )}
    </section>
  );
}
