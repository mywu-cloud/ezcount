import { useCallback, useEffect, useRef, useState, type DragEvent, type KeyboardEvent } from "react";
import { ApiError } from "../../api/http";
import Decimal from "decimal.js";
import type { BankAccount, FromStatement, PaymentMethod, QuickEntry, QuickEntryKind, QuickEntrySetup } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRoc, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { STATUS_NAMES } from "../journal/model";
import { isInvoiceNo, keypad, preview, toAmount } from "./model";
import "./quick.css";

const KINDS: { value: QuickEntryKind; label: string }[] = [
  { value: "income", label: "收入" },
  { value: "expense", label: "支出" },
  { value: "transfer", label: "轉帳" },
];

const KEYS = ["7", "8", "9", "4", "5", "6", "1", "2", "3", "0", "00", "⌫"];
const ACCEPT = "image/jpeg,image/png,image/webp,image/heic,application/pdf";
const MAX_FILE_BYTES = 10 * 1024 * 1024;

const todayRoc = () => {
  const d = new Date();
  return formatRoc(`${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`);
};

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;

interface Props {
  companyId: string;
  initialKind?: QuickEntryKind;
  /** 由對帳單建立 (B5): date, amount and direction come from the statement line. */
  fromStatement?: FromStatement;
  /** Called after a card made from a statement line is saved. */
  onSaved?(): void;
}

/**
 * 簡易記帳卡片 (05-ui-spec.md): one amount, one category, one payment method; the entry it will
 * make is previewed as the choices change. Enter saves.
 */
export function QuickEntryCard({ companyId, initialKind = "expense", fromStatement, onSaved }: Props) {
  const { call } = useSession();
  const base = `/companies/${companyId}/quick-entries`;
  const [setup, setSetup] = useState<QuickEntrySetup | null>(null);
  const [recent, setRecent] = useState<QuickEntry[]>([]);
  const statementOut = fromStatement ? new Decimal(fromStatement.amount).isNegative() : false;
  const [kind, setKind] = useState<QuickEntryKind>(fromStatement ? (statementOut ? "expense" : "income") : initialKind);
  const [amount, setAmount] = useState(fromStatement ? new Decimal(fromStatement.amount).abs().toFixed(2) : "");
  const [bankAccounts, setBankAccounts] = useState<BankAccount[]>([]);
  const [bankAccountId, setBankAccountId] = useState(fromStatement?.bankAccountId ?? "");
  const [category, setCategory] = useState<string | null>(null);
  const [method, setMethod] = useState<PaymentMethod | null>(fromStatement ? "bank" : "cash");
  const [toMethod, setToMethod] = useState<PaymentMethod | null>("bank");
  const [date, setDate] = useState(() => (fromStatement ? formatRoc(fromStatement.date) : todayRoc()));
  const [counterparty, setCounterparty] = useState("");
  const [note, setNote] = useState(fromStatement?.description ?? "");
  const [hasInvoice, setHasInvoice] = useState(false);
  const [invoiceNo, setInvoiceNo] = useState("");
  const [files, setFiles] = useState<File[]>([]);
  const [dragging, setDragging] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<Message>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const amountRef = useRef<HTMLInputElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);

  const loadRecent = useCallback(
    () => call<QuickEntry[]>(`${base}?limit=10`).then(({ data }) => setRecent(data), () => undefined),
    [call, base],
  );

  useEffect(() => {
    let cancelled = false;
    call<QuickEntrySetup>(`${base}/setup`).then(
      ({ data }) => !cancelled && setSetup(data),
      (err) => !cancelled && setMessage({ tone: "danger", text: describe(err) }),
    );
    void loadRecent();
    call<BankAccount[]>(`/companies/${companyId}/bank-accounts`).then(({ data }) => !cancelled && setBankAccounts(data), () => undefined);
    return () => {
      cancelled = true;
    };
  }, [call, base, loadRecent]);

  useEffect(() => amountRef.current?.focus(), []);

  const switchKind = (k: QuickEntryKind) => {
    setKind(k);
    setCategory(null);
    setErrors({});
  };

  const addFiles = (list: FileList | null) => {
    if (!list) return;
    const accepted: File[] = [];
    for (const f of Array.from(list)) {
      if (!ACCEPT.split(",").includes(f.type)) {
        setMessage({ tone: "danger", text: `「${f.name}」不是支援的格式，請用 JPEG、PNG、WebP、HEIC 圖片或 PDF。` });
      } else if (f.size > MAX_FILE_BYTES) {
        setMessage({ tone: "danger", text: `「${f.name}」超過 10 MB，請縮小照片後再附上。` });
      } else {
        accepted.push(f);
      }
    }
    setFiles((fs) => [...fs, ...accepted].slice(0, 5));
  };

  const onDrop = (e: DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setDragging(false);
    addFiles(e.dataTransfer.files);
  };

  const save = async (again: boolean) => {
    const e: Record<string, string> = {};
    const value = toAmount(amount);
    const iso = parseDateInput(date);
    if (!value) e.amount = "請輸入金額，例如 25000。";
    if (kind !== "transfer" && !category) e.category = kind === "expense" ? "請選擇這筆支出的類別。" : "請選擇這筆收入的類別。";
    if (!method) e.method = "請選擇付款方式。";
    if (kind === "transfer" && (!toMethod || toMethod === method)) e.method = "轉出與轉入要選不同的帳戶。";
    if (!iso) e.date = "日期格式不正確，請輸入民國年月日，例如 115/12/05。";
    if (hasInvoice && !isInvoiceNo(invoiceNo)) e.invoiceNo = "發票號碼是 2 個英文字母加 8 位數字，例如 AB12345678。";
    setErrors(e);
    if (Object.keys(e).length) {
      setMessage({ tone: "danger", text: Object.values(e)[0] });
      return;
    }
    setBusy(true);
    setMessage(null);
    try {
      const { data } = await call<QuickEntry>(base, {
        body: {
          kind,
          date: iso,
          categoryCode: kind === "transfer" ? null : category,
          paymentMethod: method,
          toPaymentMethod: kind === "transfer" ? toMethod : null,
          amount: value,
          counterpartyName: counterparty.trim() || null,
          note: note.trim() || null,
          hasInvoice,
          invoiceNo: hasInvoice ? invoiceNo.trim() : null,
          bankAccountId: usesBank && bankAccountId ? bankAccountId : null,
          statementLineId: fromStatement?.statementLineId ?? null,
        },
      });
      let uploadProblem = "";
      for (const f of files) {
        const form = new FormData();
        form.append("file", f, f.name);
        try {
          await call(`${base}/${data.id}/attachments`, { form });
        } catch (err) {
          uploadProblem += ` 附件「${f.name}」沒有上傳成功（${describe(err)}），可以稍後再補。`;
        }
      }
      const done =
        data.status === "posted"
          ? `已記錄 ${data.docNo}，傳票 ${data.entryNo} 已過帳。`
          : `已記錄 ${data.docNo}，傳票已送出審核，審核過帳後才會進入帳簿。`;
      setMessage({ tone: uploadProblem ? "warning" : "success", text: done + uploadProblem });
      void loadRecent();
      // 儲存並再記一筆 keeps the kind, payment method and date for the next card.
      setAmount("");
      setCategory(null);
      setCounterparty("");
      setNote("");
      setHasInvoice(false);
      setInvoiceNo("");
      setFiles([]);
      if (fromStatement) onSaved?.();
      else if (again) amountRef.current?.focus();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    const target = e.target as HTMLElement;
    if (e.key !== "Enter" || e.shiftKey || e.altKey || target.tagName === "BUTTON" || target.tagName === "TEXTAREA") return;
    if (target instanceof HTMLInputElement && (target.type === "checkbox" || target.type === "radio")) return;
    e.preventDefault();
    void save(e.ctrlKey || e.metaKey);
  };

  const usesBank = method === "bank" || (kind === "transfer" && toMethod === "bank");
  const p = setup ? preview(setup, kind, category, method, kind === "transfer" ? toMethod : null) : null;
  const shown = toAmount(amount);
  const categories = setup?.categories.filter((c) => c.kind === kind) ?? [];

  const methodGroup = (label: string, value: PaymentMethod | null, set: (m: PaymentMethod) => void, exclude?: PaymentMethod) => (
    <div className="quick-group" role="radiogroup" aria-label={label}>
      <span className="field-label">{label}</span>
      <div className="quick-options">
        {setup?.paymentMethods
          .filter((m) => m.method !== exclude)
          .map((m) => (
            <button key={m.method} type="button" role="radio" aria-checked={value === m.method} className="quick-option" onClick={() => set(m.method)}>
              {m.label}
            </button>
          ))}
      </div>
    </div>
  );

  return (
    <div className="quick" onKeyDown={onKeyDown}>
      <h1 className="shell-title">收支記帳</h1>
      {fromStatement && (
        <Notice>由對帳單建立：{formatRoc(fromStatement.date)}　{fromStatement.description}　{formatNtd(fromStatement.amount)}。儲存後會自動與這筆明細配對。</Notice>
      )}
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      <div className="quick-card card">
        <div className="quick-form">
          <div className="quick-kinds" role="radiogroup" aria-label="收支類型">
            {KINDS.map((k) => (
              <button key={k.value} type="button" role="radio" aria-checked={kind === k.value} className="quick-kind" onClick={() => switchKind(k.value)}>
                {k.label}
              </button>
            ))}
          </div>

          <label className="quick-amount" data-invalid={errors.amount ? "true" : undefined}>
            <span className="field-label">金額</span>
            <span className="quick-amount-row">
              <span className="quick-currency" aria-hidden="true">NT$</span>
              <input
                ref={amountRef}
                className="quick-amount-input"
                inputMode="decimal"
                aria-label="金額"
                aria-invalid={!!errors.amount}
                value={amount}
                placeholder="0"
                onChange={(e) => setAmount(e.target.value.replace(/[^\d.,]/g, ""))}
              />
            </span>
          </label>

          {kind !== "transfer" ? (
            <>
              <div className="quick-group" role="radiogroup" aria-label="類別" aria-invalid={!!errors.category}>
                <span className="field-label">類別</span>
                <div className="quick-options">
                  {categories.map((c) => (
                    <button
                      key={c.code}
                      type="button"
                      role="radio"
                      aria-checked={category === c.code}
                      className="quick-option"
                      disabled={!c.account.accountId}
                      title={c.account.accountId ? `${c.account.accountCode} ${c.account.accountName}` : `科目表沒有「${c.account.accountName}」`}
                      onClick={() => setCategory(c.code)}
                    >
                      {c.label}
                    </button>
                  ))}
                </div>
              </div>
              {methodGroup(kind === "expense" ? "付款方式" : "收款方式", method, setMethod)}
            </>
          ) : (
            <>
              {methodGroup("從哪裡轉出", method, (m) => {
                setMethod(m);
                if (m === toMethod) setToMethod(null);
              }, "credit_card")}
              {methodGroup("轉入哪裡", toMethod, setToMethod, method ?? undefined)}
            </>
          )}

          {usesBank && bankAccounts.length > 0 && (
            <div className="field">
              <label className="field-label" htmlFor="quick-bank">銀行帳戶</label>
              <select id="quick-bank" className="input" value={bankAccountId} disabled={!!fromStatement} onChange={(e) => setBankAccountId(e.target.value)}>
                <option value="">不指定（記在銀行存款）</option>
                {bankAccounts.filter((b) => b.isActive || b.id === bankAccountId).map((b) => (
                  <option key={b.id} value={b.id}>{b.name} {b.accountNoMasked}</option>
                ))}
              </select>
            </div>
          )}

          <div className="quick-fields">
            <div className="field">
              <label className="field-label" htmlFor="quick-date">日期</label>
              <input id="quick-date" className="input" aria-invalid={!!errors.date} value={date} onChange={(e) => setDate(e.target.value)} onBlur={() => { const iso = parseDateInput(date); if (iso) setDate(formatRoc(iso)); }} />
            </div>
            <div className="field">
              <label className="field-label" htmlFor="quick-party">對象</label>
              <input id="quick-party" className="input" maxLength={60} placeholder="例如 房東王先生" value={counterparty} onChange={(e) => setCounterparty(e.target.value)} />
            </div>
            <div className="field quick-note">
              <label className="field-label" htmlFor="quick-note">備註</label>
              <input id="quick-note" className="input" maxLength={200} value={note} onChange={(e) => setNote(e.target.value)} />
            </div>
            <label className="quick-check">
              <input type="checkbox" checked={hasInvoice} onChange={(e) => setHasInvoice(e.target.checked)} />
              有發票
            </label>
            {hasInvoice && (
              <div className="field">
                <label className="field-label" htmlFor="quick-invoice">發票號碼</label>
                <input id="quick-invoice" className="input" maxLength={11} placeholder="AB12345678" aria-invalid={!!errors.invoiceNo} value={invoiceNo} onChange={(e) => setInvoiceNo(e.target.value.toUpperCase())} />
              </div>
            )}
          </div>

          <div
            className="quick-drop"
            data-dragging={dragging}
            onDragOver={(e) => { e.preventDefault(); setDragging(true); }}
            onDragLeave={() => setDragging(false)}
            onDrop={onDrop}
          >
            <span>把收據照片或 PDF 拖到這裡，或</span>
            <button type="button" className="btn btn-secondary" onClick={() => fileRef.current?.click()}>選擇檔案／拍照</button>
            <input ref={fileRef} type="file" accept={ACCEPT} capture="environment" multiple hidden aria-label="收據附件" onChange={(e) => { addFiles(e.target.files); e.target.value = ""; }} />
            {files.length > 0 && (
              <ul className="quick-files" aria-label="待上傳的附件">
                {files.map((f, i) => (
                  <li key={`${f.name}-${i}`}>
                    {f.name}
                    <button type="button" className="btn btn-link" aria-label={`移除 ${f.name}`} onClick={() => setFiles((fs) => fs.filter((_, j) => j !== i))}>移除</button>
                  </li>
                ))}
              </ul>
            )}
          </div>
        </div>

        <aside className="quick-side">
          <div className="quick-keypad" aria-label="數字鍵盤">
            {KEYS.map((k) => (
              <button key={k} type="button" className="quick-key" aria-label={k === "⌫" ? "刪除一位" : k} onClick={() => { setAmount((a) => keypad(a.replace(/,/g, ""), k)); amountRef.current?.focus(); }}>
                {k}
              </button>
            ))}
          </div>
          <div className="quick-preview" aria-label="分錄預覽" role="status">
            <span className="field-label">分錄預覽</span>
            <p>借　{p?.debit ? p.debit.accountName : "—"}<span className="amount">{shown ? formatNtd(shown) : ""}</span></p>
            <p>貸　{p?.credit ? p.credit.accountName : "—"}<span className="amount">{shown ? formatNtd(shown) : ""}</span></p>
          </div>
          <button type="button" className="btn btn-primary" disabled={busy || !setup} onClick={() => void save(false)}>儲存（Enter）</button>
          <button type="button" className="btn btn-secondary" disabled={busy || !setup} onClick={() => void save(true)}>儲存並再記一筆</button>
        </aside>
      </div>

      <RecentList entries={recent} base={base} onChanged={loadRecent} onMessage={setMessage} />
    </div>
  );
}

function RecentList({ entries, base, onChanged, onMessage }: { entries: QuickEntry[]; base: string; onChanged(): void; onMessage(m: Message): void }) {
  const { call } = useSession();
  const [voiding, setVoiding] = useState<{ id: string; reason: string } | null>(null);
  const [deleting, setDeleting] = useState<string | null>(null);

  const remove = async (q: QuickEntry) => {
    try {
      await call(`${base}/${q.id}`, { method: "DELETE", ifMatch: `"${q.version}"` });
      onMessage({ tone: "success", text: `已刪除 ${q.docNo}。` });
      setDeleting(null);
      onChanged();
    } catch (err) {
      onMessage({ tone: "danger", text: describe(err) });
    }
  };

  const doVoid = async (q: QuickEntry, reason: string) => {
    try {
      await call(`${base}/${q.id}/void`, { body: { reason } });
      onMessage({ tone: "success", text: `已作廢 ${q.docNo}，傳票保留原號 ${q.entryNo}。` });
      setVoiding(null);
      onChanged();
    } catch (err) {
      onMessage({ tone: "danger", text: describe(err) });
    }
  };

  const open = async (q: QuickEntry, attachmentId: string, fileName: string) => {
    try {
      const { data } = await call<Blob>(`${base}/${q.id}/attachments/${attachmentId}`, { asBlob: true });
      const url = URL.createObjectURL(data);
      const a = document.createElement("a");
      a.href = url;
      a.download = fileName;
      a.click();
      setTimeout(() => URL.revokeObjectURL(url), 10_000);
    } catch (err) {
      onMessage({ tone: "danger", text: describe(err) });
    }
  };

  if (entries.length === 0) return <p className="shell-empty">還沒有收支記錄，輸入金額並選擇類別就能記下第一筆。</p>;
  return (
    <section aria-labelledby="quick-recent-title">
      <h2 id="quick-recent-title" className="quick-recent-title">最近的記錄</h2>
      <table className="journal-table">
        <thead>
          <tr>
            <th scope="col">日期</th>
            <th scope="col">單號</th>
            <th scope="col">內容</th>
            <th scope="col" className="amount">金額</th>
            <th scope="col">狀態</th>
            <th scope="col"><span className="visually-hidden">操作</span></th>
          </tr>
        </thead>
        <tbody>
          {entries.map((q) => (
            <tr key={q.id}>
              <td>{formatRoc(q.date)}</td>
              <td>{q.docNo}</td>
              <td>
                {q.kind === "transfer" ? "轉帳" : `${q.kind === "income" ? "收入" : "支出"}・${q.categoryLabel}`}
                {q.counterpartyName && `（${q.counterpartyName}）`}
                {q.attachments.map((a) => (
                  <button key={a.id} type="button" className="btn btn-link" onClick={() => void open(q, a.id, a.fileName)}>附件：{a.fileName}</button>
                ))}
              </td>
              <td className="amount">{formatNtd(q.amount)}</td>
              <td><span className="status-badge" data-status={q.status}>{STATUS_NAMES[q.status]}</span></td>
              <td>
                {q.status === "pending" &&
                  (deleting === q.id ? (
                    <>
                      <button type="button" className="btn btn-secondary" onClick={() => void remove(q)}>確定刪除</button>
                      <button type="button" className="btn btn-link" onClick={() => setDeleting(null)}>取消</button>
                    </>
                  ) : (
                    <button type="button" className="btn btn-link" onClick={() => setDeleting(q.id)}>刪除</button>
                  ))}
                {q.status === "posted" &&
                  (voiding?.id === q.id ? (
                    <span className="quick-void">
                      <input className="input" aria-label="作廢原因" placeholder="作廢原因（必填）" maxLength={200} value={voiding.reason} autoFocus onChange={(e) => setVoiding({ id: q.id, reason: e.target.value })} onKeyDown={(e) => { if (e.key === "Enter") { e.preventDefault(); e.stopPropagation(); if (voiding.reason.trim()) void doVoid(q, voiding.reason.trim()); } }} />
                      <button type="button" className="btn btn-secondary" disabled={!voiding.reason.trim()} onClick={() => void doVoid(q, voiding.reason.trim())}>確定作廢</button>
                      <button type="button" className="btn btn-link" onClick={() => setVoiding(null)}>取消</button>
                    </span>
                  ) : (
                    <button type="button" className="btn btn-link" onClick={() => setVoiding({ id: q.id, reason: "" })}>作廢</button>
                  ))}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}
