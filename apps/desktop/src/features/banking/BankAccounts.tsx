import { useCallback, useEffect, useRef, useState } from "react";
import Decimal from "decimal.js";
import { ApiError } from "../../api/http";
import type { Account, BankAccount, FromStatement, ImportResult, StatementLine } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRoc } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice, SelectField, TextField } from "../../ui/Form";
import "../journal/journal.css";
import "../quick/quick.css";
import "../receivables/receivables.css";

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;

interface Form {
  id: string | null;
  version: number;
  name: string;
  bankCode: string;
  accountNo: string;
  accountId: string;
  isActive: boolean;
}

interface Props {
  companyId: string;
  /** 一鍵建立: open the card (money out or in) or a receipt (money in) for a statement line. */
  onCreate(kind: "quick" | "receipt", from: FromStatement): void;
}

/**
 * 銀行帳戶與對帳單 (B5): bank accounts (number masked), CSV import, automatic matching
 * (equal amount, ±3 days) and one click from a statement line to a 收付款記錄.
 */
export function BankAccounts({ companyId, onCreate }: Props) {
  const { call } = useSession();
  const base = `/companies/${companyId}/bank-accounts`;
  const [accounts, setAccounts] = useState<BankAccount[] | null>(null);
  const [ledger, setLedger] = useState<Account[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [form, setForm] = useState<Form | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(async () => {
    try {
      const { data } = await call<BankAccount[]>(base);
      setAccounts(data);
      setSelected((s) => s ?? data.find((b) => b.isActive)?.id ?? null);
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    }
  }, [call, base]);

  useEffect(() => {
    void load();
    call<Account[]>(`/companies/${companyId}/accounts?postable=true`).then(
      ({ data }) => setLedger(data.filter((a) => a.category === "asset" && a.isActive)),
      () => undefined,
    );
  }, [load, call, companyId]);

  const edit = async (b: BankAccount | null) => {
    setErrors({});
    if (!b) {
      const generic = ledger.find((a) => a.name === "銀行存款");
      setForm({ id: null, version: 0, name: "", bankCode: "", accountNo: "", accountId: generic?.id ?? ledger[0]?.id ?? "", isActive: true });
      return;
    }
    setForm({ id: b.id, version: b.version, name: b.name, bankCode: b.bankCode, accountNo: "", accountId: b.accountId, isActive: b.isActive });
  };

  const save = async () => {
    if (!form) return;
    setBusy(true);
    try {
      const body = {
        name: form.name.trim(), bankCode: form.bankCode.trim(), accountNo: form.accountNo.trim() || null, accountId: form.accountId || null, isActive: form.isActive,
      };
      const { data } = form.id
        ? await call<BankAccount>(`${base}/${form.id}`, { method: "PUT", body, ifMatch: `"${form.version}"` })
        : await call<BankAccount>(base, { body });
      setMessage({ tone: "success", text: `已儲存「${data.name}」（${data.accountNoMasked}）。` });
      setForm(null);
      setSelected(data.id);
      void load();
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])));
      } else {
        setMessage({ tone: "danger", text: describe(err) });
      }
    } finally {
      setBusy(false);
    }
  };

  const current = accounts?.find((b) => b.id === selected) ?? null;

  return (
    <div className="ar-page">
      <div className="journal-head">
        <h1 className="shell-title">銀行帳戶與對帳</h1>
        <span className="shell-spacer" />
        <button type="button" className="btn btn-primary" onClick={() => void edit(null)}>＋ 新增銀行帳戶</button>
      </div>
      {message && <Notice tone={message.tone}>{message.text}</Notice>}

      {form && (
        <form className="card ar-form" noValidate aria-label={form.id ? "修改銀行帳戶" : "新增銀行帳戶"} onSubmit={(e) => { e.preventDefault(); void save(); }}>
          <div className="ar-grid">
            <TextField label="帳戶名稱" value={form.name} onValueChange={(v) => setForm({ ...form, name: v })} error={errors.name} required autoFocus hint="例如「台銀活存」。" />
            <TextField label="銀行代碼" value={form.bankCode} onValueChange={(v) => setForm({ ...form, bankCode: v })} error={errors.bankCode} inputMode="numeric" maxLength={7} required hint="3 碼，例如台灣銀行 004。" />
            <TextField
              label="帳號"
              value={form.accountNo}
              onValueChange={(v) => setForm({ ...form, accountNo: v })}
              error={errors.accountNo}
              inputMode="numeric"
              autoComplete="off"
              required={!form.id}
              hint={form.id ? "不修改請留空。帳號加密保存，畫面只顯示末 4 碼。" : "帳號加密保存，畫面只顯示末 4 碼。"}
            />
            <SelectField
              label="會計科目"
              value={form.accountId}
              onValueChange={(v) => setForm({ ...form, accountId: v })}
              options={ledger.map((a) => ({ value: a.id, label: `${a.code} ${a.name}` }))}
              hint="這個帳戶的錢記在哪個資產科目，通常是 1113 銀行存款。"
            />
          </div>
          {form.id && (
            <label className="check">
              <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />
              啟用中
            </label>
          )}
          <div className="journal-actions">
            <span className="shell-spacer" />
            <button type="button" className="btn btn-link" onClick={() => setForm(null)}>取消</button>
            <button type="submit" className="btn btn-primary" disabled={busy}>儲存</button>
          </div>
        </form>
      )}

      {accounts === null ? (
        <p>載入中…</p>
      ) : accounts.length === 0 ? (
        <p className="shell-empty">還沒有銀行帳戶。新增後就能匯入網路銀行的對帳單 CSV，自動找出還沒記帳的交易。</p>
      ) : (
        <>
          <table className="journal-table" aria-label="銀行帳戶">
            <thead>
              <tr>
                <th scope="col">帳戶</th>
                <th scope="col">銀行代碼</th>
                <th scope="col">帳號</th>
                <th scope="col">會計科目</th>
                <th scope="col" className="amount">未配對</th>
                <th scope="col"><span className="visually-hidden">操作</span></th>
              </tr>
            </thead>
            <tbody>
              {accounts.map((b) => (
                <tr key={b.id} aria-selected={b.id === selected}>
                  <td>
                    <button type="button" className="btn btn-link" aria-current={b.id === selected ? "true" : undefined} onClick={() => setSelected(b.id)}>
                      {b.name}
                    </button>
                    {!b.isActive && "（已停用）"}
                  </td>
                  <td>{b.bankCode}</td>
                  <td>{b.accountNoMasked}</td>
                  <td>{b.accountCode} {b.accountName}</td>
                  <td className="amount">{b.unmatchedLines} 筆</td>
                  <td><button type="button" className="btn btn-link" onClick={() => void edit(b)}>修改</button></td>
                </tr>
              ))}
            </tbody>
          </table>
          {current && <Statement key={current.id} companyId={companyId} bank={current} onChanged={load} onCreate={onCreate} />}
        </>
      )}
    </div>
  );
}

function Statement({ companyId, bank, onChanged, onCreate }: { companyId: string; bank: BankAccount; onChanged(): void; onCreate: Props["onCreate"] }) {
  const { call } = useSession();
  const base = `/companies/${companyId}/bank-accounts/${bank.id}`;
  const [lines, setLines] = useState<StatementLine[] | null>(null);
  const [onlyUnmatched, setOnlyUnmatched] = useState(true);
  const [message, setMessage] = useState<Message>(null);
  const [problems, setProblems] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const fileRef = useRef<HTMLInputElement>(null);

  const load = useCallback(
    () => call<StatementLine[]>(`${base}/statement-lines${onlyUnmatched ? "?unmatched=true" : ""}`).then(({ data }) => setLines(data), (err) => setMessage({ tone: "danger", text: describe(err) })),
    [call, base, onlyUnmatched],
  );
  useEffect(() => void load(), [load]);

  const importFile = async (file: File | undefined) => {
    if (!file) return;
    setBusy(true);
    setProblems([]);
    try {
      const form = new FormData();
      form.append("file", file, file.name);
      const { data } = await call<ImportResult>(`${base}/statements`, { form });
      setMessage({
        tone: data.problems.length ? "warning" : "success",
        text: `匯入 ${data.imported} 筆${data.duplicates ? `，${data.duplicates} 筆先前已匯入而略過` : ""}，自動配對 ${data.matched} 筆。對帳單明細不計入試用版筆數。`,
      });
      setProblems(data.problems);
      void load();
      onChanged();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  };

  const autoMatch = async () => {
    setBusy(true);
    try {
      const { data } = await call<{ matched: number }>(`${base}/match`, { method: "POST", body: {} });
      setMessage({ tone: "success", text: data.matched ? `又配對了 ${data.matched} 筆。` : "沒有新的配對：找不到金額相同、日期相差 3 天以內的記錄。" });
      void load();
      onChanged();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    } finally {
      setBusy(false);
    }
  };

  const unmatch = async (line: StatementLine) => {
    try {
      await call(`${base}/statement-lines/${line.id}/match`, { method: "DELETE" });
      setMessage({ tone: "success", text: `已取消 ${formatRoc(line.date)} ${line.description} 的配對。` });
      void load();
      onChanged();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    }
  };

  const from = (l: StatementLine): FromStatement => ({ bankAccountId: bank.id, statementLineId: l.id, date: l.date, amount: l.amount, description: l.description });

  return (
    <section className="ar-page" aria-labelledby="statement-title">
      <div className="journal-head">
        <h2 id="statement-title" className="quick-recent-title">{bank.name} 對帳單</h2>
        <span className="shell-spacer" />
        <label className="check">
          <input type="checkbox" checked={onlyUnmatched} onChange={(e) => setOnlyUnmatched(e.target.checked)} />
          只看未配對
        </label>
        <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => void autoMatch()}>自動配對</button>
        <button type="button" className="btn btn-primary" disabled={busy || !bank.isActive} onClick={() => fileRef.current?.click()}>匯入對帳單 CSV</button>
        <input ref={fileRef} type="file" accept=".csv,text/csv" hidden aria-label="對帳單 CSV" onChange={(e) => { void importFile(e.target.files?.[0]); e.target.value = ""; }} />
      </div>
      <p className="shell-empty">CSV 要有「日期」欄，以及「金額」或「支出」「存入」欄；民國或西元日期都可以。配對條件：金額相同、日期相差 3 天以內。</p>
      {message && <Notice tone={message.tone}>{message.text}</Notice>}
      {problems.length > 0 && (
        <ul className="ar-problems" aria-label="略過的列">
          {problems.slice(0, 20).map((p) => <li key={p}>{p}</li>)}
        </ul>
      )}
      {lines === null ? (
        <p>載入中…</p>
      ) : lines.length === 0 ? (
        <p className="shell-empty">{onlyUnmatched ? "所有明細都已配對。" : "還沒有匯入對帳單。"}</p>
      ) : (
        <table className="journal-table" aria-label="對帳單明細">
          <thead>
            <tr>
              <th scope="col">日期</th>
              <th scope="col">摘要</th>
              <th scope="col" className="amount">存入</th>
              <th scope="col" className="amount">支出</th>
              <th scope="col" className="amount">餘額</th>
              <th scope="col">配對</th>
            </tr>
          </thead>
          <tbody>
            {lines.map((l) => {
              const out = new Decimal(l.amount).isNegative();
              const abs = new Decimal(l.amount).abs().toFixed(2);
              return (
                <tr key={l.id}>
                  <td>{formatRoc(l.date)}</td>
                  <td>{l.description}</td>
                  <td className="amount">{out ? "" : formatNtd(abs)}</td>
                  <td className="amount">{out ? formatNtd(abs) : ""}</td>
                  <td className="amount">{l.balance ? formatNtd(l.balance) : ""}</td>
                  <td>
                    {l.matchedDocNo ? (
                      <>
                        {l.matchedDocType === "receipt" ? "收款單" : "收支記錄"} {l.matchedDocNo}
                        <button type="button" className="btn btn-link" onClick={() => void unmatch(l)}>取消配對</button>
                      </>
                    ) : (
                      <>
                        <button type="button" className="btn btn-link" onClick={() => onCreate("quick", from(l))}>
                          {out ? "記一筆支出" : "記一筆收入"}
                        </button>
                        {!out && (
                          <button type="button" className="btn btn-link" onClick={() => onCreate("receipt", from(l))}>建立收款單</button>
                        )}
                      </>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </section>
  );
}
