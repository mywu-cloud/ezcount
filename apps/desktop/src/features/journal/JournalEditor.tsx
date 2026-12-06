import { AttachmentPanel } from "../attachments/AttachmentPanel";
import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type KeyboardEvent,
} from "react";
import Decimal from "decimal.js";
import { ApiError } from "../../api/http";
import type {
  Account,
  EntryType,
  JournalEntry,
  JournalTemplate,
  Partner,
} from "../../api/types";
import { formatNtd, isZero } from "../../lib/money";
import { formatRoc, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { AccountCombobox } from "./AccountCombobox";
import {
  applyTemplate,
  copyPrevious,
  ENTRY_TYPE_NAMES,
  fillDifference,
  fromDto,
  newLine,
  STATUS_NAMES,
  toPayload,
  toTemplateLines,
  totals,
  type LineDraft,
} from "./model";
import "./journal.css";

const MANUAL_TYPES: EntryType[] = ["receipt", "payment", "transfer"];

/** 應收帳款 lines carry a customer so receipts can settle them (same rule as ReceivableRules). */
const isReceivable = (a: Account | undefined) => !!a && a.normalSide === "debit" && a.name.startsWith("應收帳款");

interface Props {
  companyId: string;
  entryId: string | null;
  onClose(): void;
  /** Text of the close button; defaults to 回傳票清單. */
  closeLabel?: string;
}

type Message = {
  tone: "info" | "success" | "warning" | "danger";
  text: string;
} | null;

const todayRoc = () => {
  const d = new Date();
  return formatRoc(
    `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`,
  );
};

const describe = (err: unknown) =>
  err instanceof ApiError ? `${err.title}：${err.detail}` : String(err);

/**
 * 傳票輸入 (05-ui-spec.md): Enter 下一欄、F3 複製上一列、Ctrl+B 補平差額、Ctrl+N 新增分錄、
 * Ctrl+S 儲存; the difference bar must read zero before the entry can be submitted.
 */
export function JournalEditor({ companyId, entryId, onClose, closeLabel = "回傳票清單" }: Props) {
  const { call } = useSession();
  const base = `/companies/${companyId}/journal-entries`;
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [customers, setCustomers] = useState<Partner[]>([]);
  const [templates, setTemplates] = useState<JournalTemplate[]>([]);
  const [entry, setEntry] = useState<JournalEntry | null>(null);
  const [loading, setLoading] = useState(entryId !== null);
  const [type, setType] = useState<EntryType>("payment");
  const [date, setDate] = useState(todayRoc);
  const [memo, setMemo] = useState("");
  const [lines, setLines] = useState<LineDraft[]>(() => [
    newLine(),
    newLine(),
    newLine(),
  ]);
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<Message>(null);
  const [templateName, setTemplateName] = useState<string | null>(null);
  const [voidReason, setVoidReason] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const rootRef = useRef<HTMLDivElement>(null);
  // A new entry starts on the entry type, so the whole form works from the keyboard.
  const focusAfterRender = useRef<string | null>(entryId ? null : "type");

  const editable = !entry || entry.status === "draft";
  const t = totals(lines);
  const balanced = isZero(t.difference);

  // ---------- loading ----------

  useEffect(() => {
    let cancelled = false;
    call<Account[]>(`/companies/${companyId}/accounts?postable=true`).then(
      ({ data }) => !cancelled && setAccounts(data),
      () => undefined,
    );
    call<JournalTemplate[]>(`/companies/${companyId}/journal-templates`).then(
      ({ data }) => !cancelled && setTemplates(data),
      () => undefined,
    );
    // Customers for 應收帳款 lines (B4); without sales.view the column just stays hidden.
    call<Partner[]>(`/companies/${companyId}/partners?kind=customer`).then(
      ({ data }) => !cancelled && setCustomers(data),
      () => undefined,
    );
    return () => {
      cancelled = true;
    };
  }, [call, companyId]);

  const show = useCallback((e: JournalEntry) => {
    setEntry(e);
    setType(e.entryType);
    setDate(formatRoc(e.entryDate));
    setMemo(e.memo);
    if (e.lines)
      setLines(
        e.status === "draft"
          ? [...fromDto(e.lines), newLine()]
          : fromDto(e.lines),
      );
    setDirty(false);
  }, []);

  useEffect(() => {
    if (!entryId) return;
    let cancelled = false;
    call<JournalEntry>(`${base}/${entryId}`).then(
      ({ data }) => {
        if (cancelled) return;
        show(data);
        setLoading(false);
      },
      (err) => {
        if (cancelled) return;
        setMessage({ tone: "danger", text: describe(err) });
        setLoading(false);
      },
    );
    return () => {
      cancelled = true;
    };
  }, [call, base, entryId, show]);

  useEffect(() => {
    if (!focusAfterRender.current) return;
    const nav = focusAfterRender.current;
    rootRef.current?.querySelector<HTMLElement>(nav === "type" ? `[data-nav="type"]:checked` : `[data-nav="${nav}"]`)?.focus();
    focusAfterRender.current = null;
  });

  // ---------- editing ----------

  const edit = (next: LineDraft[]) => {
    setLines(next);
    setDirty(true);
  };
  const setLine = (key: number, patch: Partial<LineDraft>) =>
    edit(lines.map((l) => (l.key === key ? { ...l, ...patch } : l)));

  const addLine = () => {
    edit([...lines, newLine()]);
    focusAfterRender.current = `acct-${lines.length}`;
  };

  /** Row of the focused cell, or the last row. */
  const currentRow = () => {
    const nav =
      (document.activeElement as HTMLElement | null)?.dataset?.nav ?? "";
    const m = /^(?:acct|partner|memo|debit|credit)-(\d+)$/.exec(nav);
    return m ? Number(m[1]) : lines.length - 1;
  };

  const moveNext = (from: HTMLElement) => {
    const fields = Array.from(
      rootRef.current?.querySelectorAll<HTMLElement>(
        "[data-nav]:not(:disabled)",
      ) ?? [],
    ).filter(
      (el) =>
        !(el instanceof HTMLInputElement && el.type === "radio" && !el.checked),
    );
    const i = fields.indexOf(from);
    if (i < 0) return;
    // A debit amount already decides the side: skip the credit cell.
    const skip =
      from.dataset.nav?.startsWith("debit-") &&
      (from as HTMLInputElement).value.trim() !== ""
        ? 2
        : 1;
    const next = fields[i + skip];
    if (next) {
      next.focus();
    } else if (editable) {
      addLine();
    }
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    const ctrl = e.ctrlKey || e.metaKey;
    const target = e.target as HTMLElement;
    if (ctrl && e.key.toLowerCase() === "s") {
      e.preventDefault();
      if (editable) void save();
    } else if (!editable) {
      return;
    } else if (ctrl && e.key.toLowerCase() === "n") {
      e.preventDefault();
      addLine();
    } else if (ctrl && e.key.toLowerCase() === "b") {
      e.preventDefault();
      const row = currentRow();
      edit(fillDifference(lines, row));
    } else if (e.key === "F3") {
      e.preventDefault();
      edit(copyPrevious(lines, currentRow()));
    } else if (
      e.key === "Enter" &&
      !ctrl &&
      !e.shiftKey &&
      !e.altKey &&
      target.dataset.nav
    ) {
      e.preventDefault();
      moveNext(target);
    }
  };

  // ---------- saving and actions ----------

  const save = async (): Promise<JournalEntry | null> => {
    const iso = parseDateInput(date);
    if (!iso) {
      setMessage({
        tone: "danger",
        text: "傳票日期格式不正確，請輸入民國年月日，例如 115/12/05。",
      });
      return null;
    }
    const payload = toPayload(lines);
    if ("error" in payload) {
      setMessage({ tone: "danger", text: payload.error });
      return null;
    }
    setBusy(true);
    try {
      const body = {
        entryDate: iso,
        entryType: type,
        memo: memo.trim(),
        lines: payload.lines,
      };
      const { data } = entry
        ? await call<JournalEntry>(`${base}/${entry.id}`, {
            method: "PUT",
            body,
            ifMatch: `"${entry.version}"`,
          })
        : await call<JournalEntry>(base, { body });
      show(data);
      setMessage({ tone: "success", text: "已儲存草稿。" });
      return data;
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
      return null;
    } finally {
      setBusy(false);
    }
  };

  const act = async (
    action: "submit" | "return" | "approve" | "post" | "void",
    body?: object,
  ) => {
    setBusy(true);
    try {
      let current = entry;
      if (action === "submit" && (!current || dirty)) {
        setBusy(false);
        current = await save();
        if (!current) return;
        setBusy(true);
      }
      const { data } = await call<JournalEntry>(
        `${base}/${current!.id}/${action}`,
        { method: "POST", body: body ?? {} },
      );
      show(data);
      setVoidReason(null);
      const done = {
        submit: "已送出審核。",
        return: "已退回草稿，可以修改後重新送出。",
        approve: "已審核，可以過帳。",
        post: `已過帳，傳票號碼 ${data.entryNo}。`,
        void: "已作廢。作廢的傳票保留原號，不能再修改。",
      }[action];
      setMessage({ tone: "success", text: done });
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    if (!entry) return;
    setBusy(true);
    try {
      await call(`${base}/${entry.id}`, {
        method: "DELETE",
        ifMatch: `"${entry.version}"`,
      });
      onClose();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
      setBusy(false);
    }
  };

  const pickTemplate = (id: string) => {
    const tpl = templates.find((x) => x.id === id);
    if (!tpl) return;
    setType(MANUAL_TYPES.includes(tpl.entryType) ? tpl.entryType : "transfer");
    if (!memo.trim()) setMemo(tpl.memo);
    edit([...applyTemplate(tpl), newLine()]);
    setMessage({
      tone: "info",
      text: `已套用範本「${tpl.name}」，請確認金額後儲存。`,
    });
    focusAfterRender.current = "acct-0";
  };

  const saveTemplate = async () => {
    const name = (templateName ?? "").trim();
    if (!name) {
      setMessage({
        tone: "danger",
        text: "請輸入範本名稱，例如「每月房租」。",
      });
      return;
    }
    const payload = toTemplateLines(lines);
    if ("error" in payload) {
      setMessage({ tone: "danger", text: payload.error });
      return;
    }
    setBusy(true);
    try {
      const { data } = await call<JournalTemplate>(
        `/companies/${companyId}/journal-templates`,
        {
          body: {
            name,
            entryType: type,
            memo: memo.trim(),
            lines: payload.lines,
          },
        },
      );
      setTemplates((ts) =>
        [...ts, data].sort((a, b) => a.name.localeCompare(b.name, "zh-TW")),
      );
      setTemplateName(null);
      setMessage({ tone: "success", text: `已存成範本「${data.name}」。` });
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  };

  // ---------- view ----------

  if (loading) return <p>載入中…</p>;

  const types =
    entry && !MANUAL_TYPES.includes(entry.entryType)
      ? [entry.entryType]
      : MANUAL_TYPES;
  const diff = new Decimal(t.difference);
  const title = entry
    ? `${ENTRY_TYPE_NAMES[entry.entryType]}${entry.entryNo ? ` ${entry.entryNo}` : ""}`
    : "新增傳票";

  return (
    <div className="journal-editor" ref={rootRef} onKeyDown={onKeyDown}>
      <div className="journal-head">
        <h1 className="shell-title">{title}</h1>
        {entry && (
          <span className="status-badge" data-status={entry.status}>
            {STATUS_NAMES[entry.status]}
            {entry.status === "pending" && entry.approvedBy ? "（已審核）" : ""}
          </span>
        )}
        <span className="shell-spacer" />
        <button type="button" className="btn btn-secondary" onClick={onClose}>
          {closeLabel}
        </button>
      </div>

      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      {entry?.status === "void" && entry.voidReason && (
        <Notice tone="warning">作廢原因：{entry.voidReason}</Notice>
      )}

      <div className="journal-header-fields card">
        <fieldset className="journal-types" disabled={!editable}>
          <legend className="field-label">傳票類別</legend>
          {types.map((x) => (
            <label key={x} className="segment">
              <input
                type="radio"
                name="entry-type"
                value={x}
                checked={type === x}
                data-nav="type"
                onChange={() => {
                  setType(x);
                  setDirty(true);
                }}
              />
              {ENTRY_TYPE_NAMES[x]}
            </label>
          ))}
        </fieldset>
        <div className="field">
          <label className="field-label" htmlFor="entry-date">
            日期
          </label>
          <input
            id="entry-date"
            className="input"
            data-nav="date"
            value={date}
            disabled={!editable}
            onChange={(e) => {
              setDate(e.target.value);
              setDirty(true);
            }}
            onBlur={() => {
              const iso = parseDateInput(date);
              if (iso) setDate(formatRoc(iso));
            }}
          />
        </div>
        <div className="field">
          <span className="field-label">傳票號碼</span>
          <span className="journal-number">
            {entry?.entryNo ?? "過帳時自動編號"}
          </span>
        </div>
        <div className="field journal-memo">
          <label className="field-label" htmlFor="entry-memo">
            摘要
          </label>
          <input
            id="entry-memo"
            className="input"
            data-nav="memo"
            maxLength={200}
            value={memo}
            disabled={!editable}
            onChange={(e) => {
              setMemo(e.target.value);
              setDirty(true);
            }}
          />
        </div>
      </div>

      {editable && (
        <div className="journal-tools">
          <label className="field-label" htmlFor="template-pick">
            常用範本
          </label>
          <select
            id="template-pick"
            className="input"
            value=""
            onChange={(e) => pickTemplate(e.target.value)}
            disabled={templates.length === 0}
          >
            <option value="">
              {templates.length ? "套用範本…" : "尚無範本"}
            </option>
            {templates.map((x) => (
              <option key={x.id} value={x.id}>
                {x.name}
              </option>
            ))}
          </select>
          {templateName === null ? (
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setTemplateName("")}
            >
              存為範本
            </button>
          ) : (
            <>
              <input
                className="input"
                aria-label="範本名稱"
                placeholder="範本名稱"
                maxLength={40}
                value={templateName}
                autoFocus
                onChange={(e) => setTemplateName(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === "Enter") {
                    e.preventDefault();
                    e.stopPropagation();
                    void saveTemplate();
                  }
                }}
              />
              <button
                type="button"
                className="btn btn-secondary"
                disabled={busy}
                onClick={() => void saveTemplate()}
              >
                儲存範本
              </button>
              <button
                type="button"
                className="btn btn-link"
                onClick={() => setTemplateName(null)}
              >
                取消
              </button>
            </>
          )}
          <span className="journal-shortcuts" aria-label="快捷鍵說明">
            Enter 下一欄　F3 複製上一列　Ctrl+B 補平差額　Ctrl+N
            新增分錄　Ctrl+S 儲存
          </span>
        </div>
      )}

      <table className="journal-table">
        <thead>
          <tr>
            <th scope="col" className="col-no">
              #
            </th>
            <th scope="col" className="col-account">
              科目
            </th>
            <th scope="col">摘要</th>
            <th scope="col" className="amount col-amount">
              借方
            </th>
            <th scope="col" className="amount col-amount">
              貸方
            </th>
            {editable && (
              <th scope="col" className="col-remove">
                <span className="visually-hidden">刪除</span>
              </th>
            )}
          </tr>
        </thead>
        <tbody>
          {lines.map((l, i) => (
            <tr key={l.key}>
              <td className="col-no">{i + 1}</td>
              <td>
                <AccountCombobox
                  accounts={accounts}
                  value={l.accountId}
                  onChange={(accountId) => setLine(l.key, { accountId })}
                  onCommit={() => {
                    // After this render, so a customer field that just appeared is next.
                    setTimeout(() => {
                      const el = rootRef.current?.querySelector<HTMLElement>(`[data-nav="acct-${i}"]`);
                      if (el) moveNext(el);
                    }, 0);
                  }}
                  label={`第 ${i + 1} 列科目`}
                  navId={`acct-${i}`}
                  disabled={!editable}
                />
                {isReceivable(accounts.find((a) => a.id === l.accountId)) && (
                  <select
                    className="input journal-partner"
                    aria-label={`第 ${i + 1} 列客戶`}
                    data-nav={`partner-${i}`}
                    value={l.partnerId}
                    disabled={!editable}
                    onChange={(e) => setLine(l.key, { partnerId: e.target.value })}
                  >
                    <option value="">{customers.length ? "客戶（應收帳款要指定）" : "尚無客戶"}</option>
                    {customers.map((c) => (
                      <option key={c.id} value={c.id}>{c.name}</option>
                    ))}
                    {l.partnerId && !customers.some((c) => c.id === l.partnerId) && <option value={l.partnerId}>（其他客戶）</option>}
                  </select>
                )}
              </td>
              <td>
                <input
                  className="input"
                  aria-label={`第 ${i + 1} 列摘要`}
                  data-nav={`memo-${i}`}
                  maxLength={200}
                  value={l.memo}
                  disabled={!editable}
                  onChange={(e) => setLine(l.key, { memo: e.target.value })}
                />
              </td>
              <td>
                <input
                  className="input amount"
                  aria-label={`第 ${i + 1} 列借方`}
                  data-nav={`debit-${i}`}
                  inputMode="decimal"
                  value={l.debit}
                  disabled={!editable}
                  onChange={(e) => setLine(l.key, { debit: e.target.value })}
                />
              </td>
              <td>
                <input
                  className="input amount"
                  aria-label={`第 ${i + 1} 列貸方`}
                  data-nav={`credit-${i}`}
                  inputMode="decimal"
                  value={l.credit}
                  disabled={!editable}
                  onChange={(e) => setLine(l.key, { credit: e.target.value })}
                />
              </td>
              {editable && (
                <td className="col-remove">
                  <button
                    type="button"
                    className="btn btn-link"
                    aria-label={`刪除第 ${i + 1} 列`}
                    disabled={lines.length <= 2}
                    onClick={() => edit(lines.filter((x) => x.key !== l.key))}
                  >
                    刪除
                  </button>
                </td>
              )}
            </tr>
          ))}
        </tbody>
        <tfoot>
          <tr>
            <td />
            <th scope="row" colSpan={2}>
              合計
            </th>
            <td className="amount">{formatNtd(t.debit)}</td>
            <td className="amount">{formatNtd(t.credit)}</td>
            {editable && <td />}
          </tr>
        </tfoot>
      </table>
      {editable && (
        <button type="button" className="btn-dashed" onClick={addLine}>
          ＋ 新增分錄（Ctrl+N）
        </button>
      )}

      <div className="difference-bar" role="status" data-balanced={balanced}>
        {balanced
          ? isZero(t.debit)
            ? "尚未輸入金額。"
            : "借貸平衡。"
          : `借貸差額 ${formatNtd(diff.abs().toFixed(2))}（${diff.isPositive() ? "借方多" : "貸方多"}），平衡後才能送出。按 Ctrl+B 可在目前這列補平。`}
      </div>

      <div className="journal-actions">
        {editable && (
          <>
            {entry &&
              (confirmDelete ? (
                <>
                  <span>確定刪除這張草稿？刪除後無法復原。</span>
                  <button
                    type="button"
                    className="btn btn-secondary"
                    disabled={busy}
                    onClick={() => void remove()}
                  >
                    確定刪除
                  </button>
                  <button
                    type="button"
                    className="btn btn-link"
                    onClick={() => setConfirmDelete(false)}
                  >
                    取消
                  </button>
                </>
              ) : (
                <button
                  type="button"
                  className="btn btn-link"
                  onClick={() => setConfirmDelete(true)}
                >
                  刪除草稿
                </button>
              ))}
            <span className="shell-spacer" />
            <button
              type="button"
              className="btn btn-secondary"
              disabled={busy}
              onClick={() => void save()}
            >
              儲存草稿（Ctrl+S）
            </button>
            <button
              type="button"
              className="btn btn-primary"
              disabled={busy || !balanced || isZero(t.debit)}
              onClick={() => void act("submit")}
            >
              送出審核
            </button>
          </>
        )}
        {entry?.status === "pending" && (
          <>
            <span className="shell-spacer" />
            <button
              type="button"
              className="btn btn-secondary"
              disabled={busy}
              onClick={() => void act("return")}
            >
              退回草稿
            </button>
            {entry.approvedBy ? (
              <button
                type="button"
                className="btn btn-primary"
                disabled={busy}
                onClick={() => void act("post")}
              >
                過帳
              </button>
            ) : (
              <button
                type="button"
                className="btn btn-primary"
                disabled={busy}
                onClick={() => void act("approve")}
              >
                審核
              </button>
            )}
          </>
        )}
        {entry?.status === "posted" &&
          (voidReason === null ? (
            <>
              <span className="shell-spacer" />
              <button
                type="button"
                className="btn btn-secondary"
                onClick={() => setVoidReason("")}
              >
                作廢
              </button>
            </>
          ) : (
            <>
              <input
                className="input journal-void-reason"
                aria-label="作廢原因"
                placeholder="作廢原因（必填）"
                maxLength={200}
                value={voidReason}
                autoFocus
                onChange={(e) => setVoidReason(e.target.value)}
              />
              <button
                type="button"
                className="btn btn-primary"
                disabled={busy || !voidReason.trim()}
                onClick={() => void act("void", { reason: voidReason.trim() })}
              >
                確定作廢
              </button>
              <button
                type="button"
                className="btn btn-link"
                onClick={() => setVoidReason(null)}
              >
                取消
              </button>
            </>
          ))}
      </div>
      {entry && <AttachmentPanel baseUrl={`${base}/${entry.id}/attachments`} canUpload={entry.status !== "void"} />}
    </div>
  );
}
