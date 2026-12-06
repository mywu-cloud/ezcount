import { useCallback, useEffect, useRef, useState } from "react";
import { AttachmentPanel } from "../attachments/AttachmentPanel";
import Decimal from "decimal.js";
import { ApiError } from "../../api/http";
import type { BankAccount, DocumentLock, FromStatement, OpenItem, Partner, PaymentMethod, Receipt } from "../../api/types";
import { formatNtd, parseAmount } from "../../lib/money";
import { formatRoc, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { STATUS_NAMES } from "../journal/model";
import "../journal/journal.css";
import "../quick/quick.css";
import "./receivables.css";

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
const todayRoc = () => {
  const d = new Date();
  return formatRoc(`${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`);
};
const METHODS: { value: PaymentMethod; label: string; account: string }[] = [
  { value: "bank", label: "銀行存款", account: "銀行存款" },
  { value: "cash", label: "現金", account: "現金" },
];
/** Renew the edit lock this often while the user is active (it lapses after 15 idle minutes). */
const RENEW_MS = 4 * 60 * 1000;

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;
interface Row {
  item: OpenItem;
  checked: boolean;
  amount: string;
}

/**
 * 收款單 (05-ui-spec.md): customer, date and method on top, the customer's open receivables to
 * settle below, entry preview on the right. Drafts are edited under the 單據編輯鎖.
 */
export function ReceiptEditor({
  companyId,
  receiptId,
  onClose,
  fromStatement,
}: {
  companyId: string;
  receiptId: string | null;
  onClose(): void;
  /** 由對帳單建立 (B5): date and bank account come from the statement line; the total must equal it. */
  fromStatement?: FromStatement;
}) {
  const { call, session } = useSession();
  const base = `/companies/${companyId}/receipts`;
  const [receipt, setReceipt] = useState<Receipt | null>(null);
  const [customers, setCustomers] = useState<Partner[]>([]);
  const [partnerId, setPartnerId] = useState("");
  const [date, setDate] = useState(() => (fromStatement ? formatRoc(fromStatement.date) : todayRoc()));
  const [method, setMethod] = useState<PaymentMethod>("bank");
  const [note, setNote] = useState(fromStatement?.description ?? "");
  const [bankAccounts, setBankAccounts] = useState<BankAccount[]>([]);
  const [bankAccountId, setBankAccountId] = useState(fromStatement?.bankAccountId ?? "");
  const [rows, setRows] = useState<Row[]>([]);
  const [lock, setLock] = useState<DocumentLock | null>(null);
  const [lockedBy, setLockedBy] = useState<string | null>(null);
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const [voidReason, setVoidReason] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const active = useRef(false);
  const holding = useRef(false);

  const isDraft = !receipt || receipt.status === "draft";
  const editable = isDraft && (!receipt || (lock !== null && lock.userId === session?.user.id));

  // ---------- loading ----------

  useEffect(() => {
    call<Partner[]>(`/companies/${companyId}/partners?kind=customer`).then(({ data }) => setCustomers(data), () => undefined);
    call<BankAccount[]>(`/companies/${companyId}/bank-accounts`).then(({ data }) => setBankAccounts(data), () => undefined);
  }, [call, companyId]);

  const loadItems = useCallback(
    async (pid: string, current: Receipt | null) => {
      if (!pid) {
        setRows([]);
        return;
      }
      const except = current ? `&exceptReceipt=${current.id}` : "";
      const { data } = await call<OpenItem[]>(`/companies/${companyId}/receivables?partnerId=${pid}${except}`);
      const allocated = new Map((current?.partnerId === pid ? current.allocations : []).map((a) => [a.lineId, a.amount]));
      setRows(data.map((item) => ({ item, checked: allocated.has(item.lineId), amount: allocated.get(item.lineId) ?? item.open })));
    },
    [call, companyId],
  );

  const show = useCallback(
    (r: Receipt) => {
      setReceipt(r);
      setPartnerId(r.partnerId);
      setDate(formatRoc(r.date));
      setMethod(r.paymentMethod);
      setNote(r.note ?? "");
      setBankAccountId(r.bankAccountId ?? "");
      setLock(r.lock);
      if (r.status === "draft") void loadItems(r.partnerId, r);
    },
    [loadItems],
  );

  const takeLock = useCallback(async (id: string) => {
    try {
      const { data } = await call<DocumentLock>(`${base}/${id}/lock`, { method: "POST" });
      setLock(data);
      setLockedBy(null);
      holding.current = true;
    } catch (err) {
      holding.current = false;
      if (err instanceof ApiError && err.code === "DOCUMENT_LOCKED") setLockedBy(err.detail);
      else if (!(err instanceof ApiError && err.code === "DOCUMENT_NOT_EDITABLE")) setMessage({ tone: "danger", text: describe(err) });
    }
  }, [call, base]);

  useEffect(() => {
    if (!receiptId) return;
    let cancelled = false;
    call<Receipt>(`${base}/${receiptId}`).then(
      async ({ data }) => {
        if (cancelled) return;
        show(data);
        if (data.status === "draft") await takeLock(data.id);
      },
      (err) => !cancelled && setMessage({ tone: "danger", text: describe(err) }),
    );
    return () => {
      cancelled = true;
    };
  }, [call, base, receiptId, show, takeLock]);

  // Keep the lock while the user works; give it back when the editor closes.
  useEffect(() => {
    const id = receipt?.id;
    if (!id) return;
    const timer = setInterval(() => {
      if (holding.current && active.current) {
        active.current = false;
        void call(`${base}/${id}/lock`, { method: "POST" }).catch(() => (holding.current = false));
      }
    }, RENEW_MS);
    return () => {
      clearInterval(timer);
      if (holding.current) {
        holding.current = false;
        void call(`${base}/${id}/lock`, { method: "DELETE" }).catch(() => undefined);
      }
    };
  }, [call, base, receipt?.id]);

  // ---------- editing ----------

  const choose = (pid: string) => {
    setPartnerId(pid);
    void loadItems(pid, receipt);
  };
  const setRow = (lineId: string, patch: Partial<Row>) => setRows((rs) => rs.map((r) => (r.item.lineId === lineId ? { ...r, ...patch } : r)));

  const chosen = rows.filter((r) => r.checked);
  const total = chosen.reduce((acc, r) => acc.plus(parseAmount(r.amount) ?? "0"), new Decimal(0)).toFixed(2);
  const byAccount = new Map<string, Decimal>();
  for (const r of chosen) byAccount.set(r.item.accountName, (byAccount.get(r.item.accountName) ?? new Decimal(0)).plus(parseAmount(r.amount) ?? "0"));

  const save = async (): Promise<Receipt | null> => {
    const iso = parseDateInput(date);
    let problem: string | null = null;
    if (!partnerId) problem = "請選擇客戶。";
    else if (!iso) problem = "收款日期格式不正確，請輸入民國年月日，例如 115/12/05。";
    else if (chosen.length === 0) problem = "請勾選這次收到的應收帳款。";
    for (const r of chosen) {
      if (problem) break;
      const a = parseAmount(r.amount);
      if (!a || new Decimal(a).lte(0)) problem = `「${r.item.memo}」的收款金額要大於 0。`;
      else if (new Decimal(a).gt(r.item.open)) problem = `「${r.item.memo}」只剩 ${formatNtd(r.item.open)} 未收。`;
    }
    if (problem) {
      setMessage({ tone: "danger", text: problem });
      return null;
    }
    setBusy(true);
    try {
      const body = {
        partnerId, date: iso, paymentMethod: method, note: note.trim() || null,
        allocations: chosen.map((r) => ({ lineId: r.item.lineId, amount: parseAmount(r.amount) })),
        bankAccountId: method === "bank" && bankAccountId ? bankAccountId : null,
        statementLineId: !receipt && fromStatement ? fromStatement.statementLineId : null,
      };
      const { data } = receipt
        ? await call<Receipt>(`${base}/${receipt.id}`, { method: "PUT", body, ifMatch: `"${receipt.version}"` })
        : await call<Receipt>(base, { body });
      holding.current = data.lock?.userId === session?.user.id;
      show(data);
      setMessage({ tone: "success", text: `已儲存收款單 ${data.docNo}。` });
      return data;
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
      return null;
    } finally {
      setBusy(false);
    }
  };

  const act = async (action: "submit" | "return" | "approve" | "post" | "void", body?: object) => {
    let current = receipt;
    if (action === "submit") {
      current = await save();
      if (!current) return;
    }
    setBusy(true);
    try {
      const { data } = await call<Receipt>(`${base}/${current!.id}/${action}`, { method: "POST", body: body ?? {} });
      if (action === "submit") holding.current = false;
      show(data);
      setVoidReason(null);
      setMessage({
        tone: "success",
        text: {
          submit: "已送出審核。",
          return: "已退回草稿，可以修改後重新送出。",
          approve: "已審核，可以過帳。",
          post: `已過帳，拋轉傳票 ${data.entryNo}。`,
          void: "已作廢，應收帳款恢復為未收。",
        }[action],
      });
      if (action === "return") await takeLock(data.id);
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    if (!receipt) return;
    setBusy(true);
    try {
      await call(`${base}/${receipt.id}`, { method: "DELETE", ifMatch: `"${receipt.version}"` });
      holding.current = false;
      onClose();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
      setBusy(false);
    }
  };

  const title = receipt ? `收款單 ${receipt.docNo}` : "新增收款單";

  return (
    <div className="ar-page" onKeyDown={() => (active.current = true)} onPointerDown={() => (active.current = true)}>
      <div className="journal-head">
        <h1 className="shell-title">{title}</h1>
        {receipt && (
          <span className="status-badge" data-status={receipt.status}>
            {STATUS_NAMES[receipt.status]}
            {receipt.status === "pending" && receipt.approvedBy ? "（已審核）" : ""}
          </span>
        )}
        <span className="shell-spacer" />
        <button type="button" className="btn btn-secondary" onClick={onClose}>回收款單清單</button>
      </div>

      {fromStatement && !receipt && (
        <Notice>由對帳單建立：{formatRoc(fromStatement.date)}　{fromStatement.description}　{formatNtd(fromStatement.amount)}。收款合計要等於這個金額，儲存後會自動配對。</Notice>
      )}
      {receipt?.status === "draft" &&
        (editable ? (
          <Notice tone="info">這張單據由你編輯中，閒置 15 分鐘後會自動釋放給其他人。</Notice>
        ) : (
          <div className="ar-lock">
            <Notice tone="warning">{lockedBy ?? "目前沒有取得編輯鎖，畫面為唯讀。"}</Notice>
            <button type="button" className="btn btn-secondary" onClick={() => receipt && void takeLock(receipt.id)}>重試</button>
          </div>
        ))}
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      {receipt?.status === "void" && receipt.voidReason && <Notice tone="warning">作廢原因：{receipt.voidReason}</Notice>}

      <div className="ar-body">
        <div className="ar-page">
          <div className="card ar-grid">
            <div className="field">
              <label className="field-label" htmlFor="receipt-customer">客戶</label>
              <select id="receipt-customer" className="input" value={partnerId} disabled={!editable} onChange={(e) => choose(e.target.value)}>
                <option value="">{customers.length ? "選擇客戶…" : "尚無客戶，請先到「客戶與廠商」建立"}</option>
                {customers.map((c) => (
                  <option key={c.id} value={c.id}>{c.name}</option>
                ))}
                {receipt && !customers.some((c) => c.id === receipt.partnerId) && <option value={receipt.partnerId}>{receipt.partnerName}</option>}
              </select>
            </div>
            <div className="field">
              <label className="field-label" htmlFor="receipt-date">收款日期</label>
              <input id="receipt-date" className="input" value={date} disabled={!editable} onChange={(e) => setDate(e.target.value)} onBlur={() => { const iso = parseDateInput(date); if (iso) setDate(formatRoc(iso)); }} />
            </div>
            <fieldset className="journal-types" disabled={!editable || !!fromStatement}>
              <legend className="field-label">收款方式</legend>
              {METHODS.map((m) => (
                <label key={m.value} className="segment">
                  <input type="radio" name="receipt-method" checked={method === m.value} onChange={() => setMethod(m.value)} />
                  {m.label}
                </label>
              ))}
            </fieldset>
            {method === "bank" && bankAccounts.length > 0 && (
              <div className="field">
                <label className="field-label" htmlFor="receipt-bank">銀行帳戶</label>
                <select id="receipt-bank" className="input" value={bankAccountId} disabled={!editable || !!fromStatement} onChange={(e) => setBankAccountId(e.target.value)}>
                  <option value="">不指定（記在銀行存款）</option>
                  {bankAccounts.filter((b) => b.isActive || b.id === bankAccountId).map((b) => (
                    <option key={b.id} value={b.id}>{b.name} {b.accountNoMasked}</option>
                  ))}
                </select>
              </div>
            )}
            <div className="field">
              <label className="field-label" htmlFor="receipt-note">備註</label>
              <input id="receipt-note" className="input" maxLength={200} value={note} disabled={!editable} onChange={(e) => setNote(e.target.value)} />
            </div>
          </div>

          {isDraft ? (
            partnerId &&
            (rows.length === 0 ? (
              <p className="shell-empty">這位客戶目前沒有未收的應收帳款。應收帳款來自已過帳、借記「應收帳款」並指定這位客戶的傳票。</p>
            ) : (
              <table className="journal-table" aria-label="未收的應收帳款">
                <thead>
                  <tr>
                    <th scope="col"><span className="visually-hidden">選擇</span></th>
                    <th scope="col">入帳日</th>
                    <th scope="col">到期日</th>
                    <th scope="col">傳票</th>
                    <th scope="col">摘要</th>
                    <th scope="col" className="amount">未收</th>
                    <th scope="col" className="amount col-amount">本次收款</th>
                  </tr>
                </thead>
                <tbody>
                  {rows.map((r) => (
                    <tr key={r.item.lineId}>
                      <td>
                        <input type="checkbox" className="checkbox" aria-label={`收這筆：${r.item.memo}`} checked={r.checked} disabled={!editable} onChange={(e) => setRow(r.item.lineId, { checked: e.target.checked })} />
                      </td>
                      <td>{formatRoc(r.item.entryDate)}</td>
                      <td>{formatRoc(r.item.dueDate)}</td>
                      <td>{r.item.entryNo}</td>
                      <td>{r.item.memo}</td>
                      <td className="amount">{formatNtd(r.item.open)}</td>
                      <td>
                        <input className="input amount" aria-label={`本次收款：${r.item.memo}`} inputMode="decimal" value={r.amount} disabled={!editable || !r.checked} onChange={(e) => setRow(r.item.lineId, { amount: e.target.value })} />
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            ))
          ) : (
            <table className="journal-table" aria-label="沖銷明細">
              <thead>
                <tr>
                  <th scope="col">入帳日</th>
                  <th scope="col">傳票</th>
                  <th scope="col">摘要</th>
                  <th scope="col" className="amount">原金額</th>
                  <th scope="col" className="amount">本次收款</th>
                </tr>
              </thead>
              <tbody>
                {receipt!.allocations.map((a) => (
                  <tr key={a.lineId}>
                    <td>{formatRoc(a.entryDate)}</td>
                    <td>{a.entryNo}</td>
                    <td>{a.memo}</td>
                    <td className="amount">{formatNtd(a.original)}</td>
                    <td className="amount">{formatNtd(a.amount)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </div>

        <aside className="ar-side card">
          <span className="field-label">收款合計</span>
          <span className="ar-total" aria-label="收款合計">{formatNtd(isDraft ? total : receipt!.total)}</span>
          <div className="quick-preview" role="status" aria-label="傳票預覽">
            <span className="field-label">傳票預覽{receipt?.entryNo ? `（${receipt.entryNo}）` : ""}</span>
            {isDraft ? (
              <>
                <p>借　{METHODS.find((m) => m.value === method)?.account}<span className="amount">{formatNtd(total)}</span></p>
                {[...byAccount].map(([name, amount]) => (
                  <p key={name}>貸　{name}<span className="amount">{formatNtd(amount.toFixed(2))}</span></p>
                ))}
              </>
            ) : (
              <>
                <p>借　{METHODS.find((m) => m.value === receipt!.paymentMethod)?.account}<span className="amount">{formatNtd(receipt!.total)}</span></p>
                <p>貸　應收帳款<span className="amount">{formatNtd(receipt!.total)}</span></p>
              </>
            )}
          </div>
          {editable && (
            <>
              <button type="button" className="btn btn-primary" disabled={busy || chosen.length === 0} onClick={() => void act("submit")}>送出審核</button>
              <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => void save()}>儲存草稿</button>
              {receipt &&
                (confirmDelete ? (
                  <>
                    <span>確定刪除這張草稿？刪除後無法復原。</span>
                    <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => void remove()}>確定刪除</button>
                    <button type="button" className="btn btn-link" onClick={() => setConfirmDelete(false)}>取消</button>
                  </>
                ) : (
                  <button type="button" className="btn btn-link" onClick={() => setConfirmDelete(true)}>刪除草稿</button>
                ))}
            </>
          )}
          {receipt?.status === "pending" && (
            <>
              {receipt.approvedBy ? (
                <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void act("post")}>過帳</button>
              ) : (
                <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void act("approve")}>審核</button>
              )}
              <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => void act("return")}>退回草稿</button>
            </>
          )}
          {receipt?.status === "posted" &&
            (voidReason === null ? (
              <button type="button" className="btn btn-secondary" onClick={() => setVoidReason("")}>作廢</button>
            ) : (
              <>
                <input className="input" aria-label="作廢原因" placeholder="作廢原因（必填）" maxLength={200} value={voidReason} autoFocus onChange={(e) => setVoidReason(e.target.value)} />
                <button type="button" className="btn btn-primary" disabled={busy || !voidReason.trim()} onClick={() => void act("void", { reason: voidReason.trim() })}>確定作廢</button>
                <button type="button" className="btn btn-link" onClick={() => setVoidReason(null)}>取消</button>
              </>
            ))}
          {receipt && <AttachmentPanel baseUrl={`${base}/${receipt.id}/attachments`} canUpload={receipt.status !== "void"} />}
        </aside>
      </div>
    </div>
  );
}
