import { useCallback, useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type {
  BankAccount, Company, IncomeType, MediaProblem, PaymentMethod, SlipIssueMethod, Withholding, WithholdingCalculation, WithholdingCodes, WithholdingSummary,
} from "../../api/types";
import { saveBlob } from "../../lib/download";
import { formatNtd, subtract } from "../../lib/money";
import { formatRoc, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice, SelectField, TextField } from "../../ui/Form";
import { STATUS_NAMES } from "../journal/model";
import "../journal/journal.css";
import "../quick/quick.css";
import "../receivables/receivables.css";
import { checkDetailCode, detailField, ISSUE_METHODS, mediaFileName } from "./model";

const TYPES: { value: IncomeType; label: string }[] = [
  { value: "professional", label: "9A 執行業務報酬（律師、會計師、設計師等）" },
  { value: "royalty", label: "9B 稿費、版稅、講演鐘點費" },
  { value: "rent", label: "51 租金" },
  { value: "salary_non_fixed", label: "50 兼職或非每月薪資" },
  { value: "interest", label: "5A 利息" },
  { value: "prize", label: "91 競賽獎金" },
  { value: "other", label: "92 其他所得" },
];

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
const todayRoc = () => {
  const d = new Date();
  return formatRoc(`${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`);
};

type Message = { tone: "info" | "success" | "warning" | "danger"; text: string } | null;

interface Form {
  incomeType: IncomeType;
  payeeName: string;
  payeeId: string;
  payeeAddress: string;
  payDate: string;
  gross: string;
  nhiExempt: boolean;
  detailCode: string;
  method: PaymentMethod;
  bankAccountId: string;
  note: string;
}

const emptyForm = (): Form => ({
  incomeType: "professional", payeeName: "", payeeId: "", payeeAddress: "", payDate: todayRoc(), gross: "", nhiExempt: false,
  detailCode: "", method: "bank", bankAccountId: "", note: "",
});

/**
 * 扣繳與二代健保補充保費 (B6): pay a resident individual with income tax and NHI supplement
 * withheld (amounts from the legal parameters of the payment date), and the yearly summary
 * for the 扣免繳憑單.
 */
export function WithholdingPage({ companyId }: { companyId: string }) {
  const { call } = useSession();
  const base = `/companies/${companyId}/withholdings`;
  const [form, setForm] = useState<Form>(emptyForm);
  const [calc, setCalc] = useState<WithholdingCalculation | null>(null);
  const [calcError, setCalcError] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<Message>(null);
  const [busy, setBusy] = useState(false);
  const [list, setList] = useState<Withholding[]>([]);
  const [year, setYear] = useState(() => new Date().getFullYear());
  const [summary, setSummary] = useState<WithholdingSummary | null>(null);
  const [bankAccounts, setBankAccounts] = useState<BankAccount[]>([]);
  const [voiding, setVoiding] = useState<{ id: string; reason: string } | null>(null);
  const [codes, setCodes] = useState<WithholdingCodes | null>(null);
  const [company, setCompany] = useState<Company | null>(null);
  const [filing, setFiling] = useState<{ id: string; detailCode: string; payeeAddress: string; error?: string } | null>(null);
  const [media, setMedia] = useState({ taxOfficeCode: "", unitTaxRegNo: "", contactName: "", contactPhone: "", contactEmail: "", issueMethod: "electronic" as SlipIssueMethod });
  const [mediaProblems, setMediaProblems] = useState<MediaProblem[]>([]);

  const load = useCallback(() => {
    call<Withholding[]>(`${base}?year=${year}`).then(({ data }) => setList(data), (err) => setMessage({ tone: "danger", text: describe(err) }));
    call<WithholdingSummary>(`${base}/summary?year=${year}`).then(({ data }) => setSummary(data), () => setSummary(null));
  }, [call, base, year]);
  useEffect(() => load(), [load]);
  useEffect(() => {
    call<BankAccount[]>(`/companies/${companyId}/bank-accounts`).then(({ data }) => setBankAccounts(data), () => undefined);
    call<WithholdingCodes>(`/companies/${companyId}/withholdings/codes`).then(({ data }) => setCodes(data), () => undefined);
    call<Company>(`/companies/${companyId}`).then(({ data }) => setCompany(data), () => undefined);
  }, [call, companyId]);

  // Live preview from the server: the legal numbers live there (CLAUDE.md rule 7).
  useEffect(() => {
    const gross = form.gross.replace(/,/g, "").trim();
    const iso = parseDateInput(form.payDate);
    if (!/^\d+$/.test(gross) || Number(gross.length) > 12 || gross === "0" || !iso) {
      setCalc(null);
      setCalcError(null);
      return;
    }
    let cancelled = false;
    const timer = setTimeout(() => {
      call<WithholdingCalculation>(`${base}/calculate`, { body: { incomeType: form.incomeType, gross, payDate: iso, nhiExempt: form.nhiExempt } }).then(
        ({ data }) => {
          if (cancelled) return;
          setCalc(data);
          setCalcError(null);
        },
        (err) => {
          if (cancelled) return;
          setCalc(null);
          setCalcError(describe(err));
        },
      );
    }, 250);
    return () => {
      cancelled = true;
      clearTimeout(timer);
    };
  }, [call, base, form.incomeType, form.gross, form.payDate, form.nhiExempt]);

  const set = (k: keyof Form) => (v: string) => setForm((f) => ({ ...f, [k]: v }));

  const save = async () => {
    const iso = parseDateInput(form.payDate);
    const gross = form.gross.replace(/,/g, "").trim();
    const e: Record<string, string> = {};
    if (!form.payeeName.trim()) e.payeeName = "請輸入所得人姓名。";
    if (!/^[A-Za-z][12]\d{8}$/.test(form.payeeId.trim())) e.payeeId = "請輸入身分證統一編號，例如 A123456789。";
    if (!form.payeeAddress.trim()) e.payeeAddress = "請輸入所得人地址（戶籍地址），申報扣繳憑單時需要。";
    if (!iso) e.payDate = "給付日期格式不正確，例如 115/12/05。";
    if (!/^\d+$/.test(gross) || gross === "0") e.gross = "請輸入給付總額（整數元）。";
    const detail = checkDetailCode(form.incomeType, form.detailCode, codes);
    if (detail) e.detailCode = detail;
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const { data } = await call<Withholding>(base, {
        body: {
          incomeType: form.incomeType, payeeName: form.payeeName.trim(), payeeId: form.payeeId.trim(), payeeAddress: form.payeeAddress.trim(),
          payDate: iso, gross, nhiExempt: form.nhiExempt, detailCode: form.detailCode.trim().toUpperCase() || null, paymentMethod: form.method,
          bankAccountId: form.method === "bank" && form.bankAccountId ? form.bankAccountId : null, note: form.note.trim() || null,
        },
      });
      setMessage({
        tone: "success",
        text: `已記錄 ${data.docNo}：實付 ${formatNtd(data.net)}，代扣所得稅 ${formatNtd(data.tax)}、補充保費 ${formatNtd(data.nhi)}。${
          data.status === "posted" ? `傳票 ${data.entryNo} 已過帳。` : "傳票已送出審核。"
        }`,
      });
      setForm((f) => ({ ...emptyForm(), incomeType: f.incomeType, payDate: f.payDate, method: f.method, bankAccountId: f.bankAccountId }));
      setYear(Number(iso!.slice(0, 4)));
      load();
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

  const doVoid = async (w: Withholding, reason: string) => {
    try {
      await call(`${base}/${w.id}/void`, { body: { reason } });
      setVoiding(null);
      setMessage({ tone: "success", text: `已作廢 ${w.docNo}，不會列入扣繳憑單。` });
      load();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    }
  };

  const saveFiling = async (w: Withholding) => {
    if (!filing) return;
    const problem = checkDetailCode(w.incomeType, filing.detailCode, codes) ?? (filing.payeeAddress.trim() ? undefined : "請輸入所得人地址。");
    if (problem) {
      setFiling({ ...filing, error: problem });
      return;
    }
    try {
      await call(`${base}/${w.id}/filing-info`, {
        method: "PUT", ifMatch: `"${w.version}"`,
        body: { detailCode: filing.detailCode.trim().toUpperCase() || null, payeeAddress: filing.payeeAddress.trim() },
      });
      setFiling(null);
      setMessage({ tone: "success", text: `已更新 ${w.docNo} 的申報資料。` });
      load();
    } catch (err) {
      setFiling({ ...filing, error: err instanceof ApiError ? (Object.values(err.fieldErrors)[0]?.[0] ?? describe(err)) : describe(err) });
    }
  };

  const downloadMedia = async () => {
    setMediaProblems([]);
    try {
      const { data } = await call<Blob>(`${base}/media-file`, {
        asBlob: true,
        body: {
          year, taxOfficeCode: media.taxOfficeCode, unitTaxRegNo: media.unitTaxRegNo.trim() || null, contactName: media.contactName.trim(),
          contactPhone: media.contactPhone.trim(), contactEmail: media.contactEmail.trim() || null, issueMethod: media.issueMethod,
        },
      });
      saveBlob(data, mediaFileName(company?.taxId ?? "00000000", year));
      setMessage({ tone: "success", text: `已產生 ${year - 1911} 年度扣繳媒體檔。請到財政部「各類所得憑單資料電子申報系統」檢核後再上傳申報。` });
    } catch (err) {
      const problems = err instanceof ApiError ? (err.extra.problems as MediaProblem[] | undefined) : undefined;
      if (problems?.length) setMediaProblems(problems);
      else setMessage({ tone: "danger", text: describe(err) });
    }
  };

  const remove = async (w: Withholding) => {
    try {
      await call(`${base}/${w.id}`, { method: "DELETE", ifMatch: `"${w.version}"` });
      setMessage({ tone: "success", text: `已刪除 ${w.docNo}。` });
      load();
    } catch (err) {
      setMessage({ tone: "danger", text: describe(err) });
    }
  };

  return (
    <div className="ar-page">
      <h1 className="shell-title">扣繳與補充保費</h1>
      <p className="shell-empty">付款給個人（本國居住者）時，依付款日的法規參數計算應扣的所得稅與二代健保補充保費，並保留扣繳紀錄供年度申報。</p>
      {message && <Notice tone={message.tone}>{message.text}</Notice>}

      <div className="ar-body">
        <form className="card ar-form" noValidate aria-label="付款並扣繳" onSubmit={(e) => { e.preventDefault(); void save(); }}>
          <SelectField label="所得類別" value={form.incomeType} onValueChange={(v) => setForm({ ...form, incomeType: v as IncomeType, detailCode: "" })} options={TYPES} />
          <div className="ar-grid">
            <TextField label="所得人姓名" value={form.payeeName} onValueChange={set("payeeName")} error={errors.payeeName} required />
            <TextField label="身分證統一編號" value={form.payeeId} onValueChange={(v) => set("payeeId")(v.toUpperCase())} error={errors.payeeId} maxLength={10} autoComplete="off" required hint="加密保存，清單只顯示部分號碼。" />
            <TextField label="地址" value={form.payeeAddress} onValueChange={set("payeeAddress")} error={errors.payeeAddress} required />
            <TextField label="給付日期" value={form.payDate} onValueChange={set("payDate")} error={errors.payDate} required onBlur={() => { const iso = parseDateInput(form.payDate); if (iso) set("payDate")(formatRoc(iso)); }} />
            <TextField label="給付總額" value={form.gross} onValueChange={set("gross")} error={errors.gross} inputMode="numeric" required hint="扣稅前的金額，整數元。" />
            {(() => {
              const f = detailField(form.incomeType, codes);
              return f.kind === "select" ? (
                <SelectField label={f.label} value={form.detailCode} onValueChange={set("detailCode")} error={errors.detailCode} hint={f.hint}
                  options={[{ value: "", label: "請選擇" }, ...f.options.map((o) => ({ value: o.code, label: `${o.code} ${o.name}` }))]} />
              ) : (
                <TextField label={f.label} value={form.detailCode} onValueChange={(v) => set("detailCode")(v.toUpperCase())} error={errors.detailCode}
                  maxLength={f.maxLength} hint={f.hint} required={f.required} autoComplete="off" />
              );
            })()}
          </div>
          {form.incomeType !== "prize" && form.incomeType !== "other" && (
            <label className="check">
              <input type="checkbox" checked={form.nhiExempt} onChange={(e) => setForm({ ...form, nhiExempt: e.target.checked })} />
              所得人免扣補充保費（例如以執行業務所得自行投保的會計師，請保存證明）
            </label>
          )}
          <fieldset className="journal-types">
            <legend className="field-label">付款方式</legend>
            {(["bank", "cash"] as PaymentMethod[]).map((m) => (
              <label key={m} className="segment">
                <input type="radio" name="wh-method" checked={form.method === m} onChange={() => setForm({ ...form, method: m })} />
                {m === "bank" ? "銀行存款" : "現金"}
              </label>
            ))}
          </fieldset>
          {form.method === "bank" && bankAccounts.length > 0 && (
            <SelectField
              label="銀行帳戶"
              value={form.bankAccountId}
              onValueChange={set("bankAccountId")}
              options={[{ value: "", label: "不指定（記在銀行存款）" }, ...bankAccounts.filter((b) => b.isActive).map((b) => ({ value: b.id, label: `${b.name} ${b.accountNoMasked}` }))]}
            />
          )}
          <TextField label="備註" value={form.note} onValueChange={set("note")} maxLength={200} />
          <div className="journal-actions">
            <span className="shell-spacer" />
            <button type="submit" className="btn btn-primary" disabled={busy || !calc}>付款並記錄</button>
          </div>
        </form>

        <aside className="ar-side card" aria-label="扣繳試算">
          <span className="field-label">扣繳試算</span>
          {calcError && <Notice tone="danger">{calcError}</Notice>}
          {calc ? (
            <>
              <dl className="wh-calc">
                <dt>給付總額</dt><dd>{formatNtd(calc.gross)}</dd>
                <dt>代扣所得稅（{calc.formatCode}）</dt><dd>{formatNtd(calc.tax)}</dd>
                <dt>代扣補充保費</dt><dd>{formatNtd(calc.nhi)}</dd>
                <dt>實付金額</dt><dd className="ar-total">{formatNtd(calc.net)}</dd>
              </dl>
              <p className="shell-empty">{calc.taxNote}</p>
              <p className="shell-empty">{calc.nhiNote}</p>
              <div className="quick-preview" role="status" aria-label="傳票預覽">
                <span className="field-label">傳票預覽</span>
                <p>借　{calc.expenseAccountName}<span className="amount">{formatNtd(calc.gross)}</span></p>
                {calc.tax !== "0.00" && <p>貸　代扣所得稅<span className="amount">{formatNtd(calc.tax)}</span></p>}
                {calc.nhi !== "0.00" && <p>貸　代扣二代健保補充保費<span className="amount">{formatNtd(calc.nhi)}</span></p>}
                <p>貸　{form.method === "bank" ? "銀行存款" : "現金"}<span className="amount">{formatNtd(calc.net)}</span></p>
              </div>
            </>
          ) : (
            !calcError && <p className="shell-empty">輸入給付總額後顯示。</p>
          )}
        </aside>
      </div>

      <div className="journal-head">
        <h2 className="quick-recent-title">扣繳紀錄</h2>
        <span className="shell-spacer" />
        <label className="field-label" htmlFor="wh-year">年度</label>
        <select id="wh-year" className="input" value={year} onChange={(e) => setYear(Number(e.target.value))}>
          {Array.from({ length: 4 }, (_, i) => new Date().getFullYear() - i).map((y) => (
            <option key={y} value={y}>{y - 1911} 年</option>
          ))}
        </select>
      </div>
      {list.length === 0 ? (
        <p className="shell-empty">{year - 1911} 年還沒有扣繳紀錄。</p>
      ) : (
        <table className="journal-table" aria-label="扣繳紀錄">
          <thead>
            <tr>
              <th scope="col">給付日</th>
              <th scope="col">單號</th>
              <th scope="col">所得人</th>
              <th scope="col">類別</th>
              <th scope="col" className="amount">給付總額</th>
              <th scope="col" className="amount">扣繳稅額</th>
              <th scope="col" className="amount">補充保費</th>
              <th scope="col">狀態</th>
              <th scope="col"><span className="visually-hidden">操作</span></th>
            </tr>
          </thead>
          <tbody>
            {list.map((w) => (
              <tr key={w.id}>
                <td>{formatRoc(w.payDate)}</td>
                <td>{w.docNo}</td>
                <td>{w.payeeName}（{w.payeeIdMasked}）</td>
                <td>{w.formatCode} {w.incomeLabel}</td>
                <td className="amount">{formatNtd(w.gross)}</td>
                <td className="amount">{formatNtd(w.tax)}</td>
                <td className="amount">{formatNtd(w.nhi)}</td>
                <td><span className="status-badge" data-status={w.status}>{STATUS_NAMES[w.status]}</span></td>
                <td>
                  {w.status !== "void" && filing?.id !== w.id && (
                    <button type="button" className="btn btn-link" onClick={() => setFiling({ id: w.id, detailCode: w.detailCode ?? "", payeeAddress: w.payeeAddress })}>申報資料</button>
                  )}
                  {filing?.id === w.id && (() => {
                    const f = detailField(w.incomeType, codes);
                    return (
                      <span className="quick-void">
                        {f.kind === "select" ? (
                          <select className="input" aria-label={f.label} value={filing.detailCode} onChange={(e) => setFiling({ ...filing, detailCode: e.target.value, error: undefined })}>
                            <option value="">{f.label}</option>
                            {f.options.map((o) => <option key={o.code} value={o.code}>{o.code} {o.name}</option>)}
                          </select>
                        ) : (
                          <input className="input" aria-label={f.label} placeholder={f.label} maxLength={12} value={filing.detailCode}
                            onChange={(e) => setFiling({ ...filing, detailCode: e.target.value.toUpperCase(), error: undefined })} />
                        )}
                        <input className="input" aria-label="所得人地址" value={filing.payeeAddress} onChange={(e) => setFiling({ ...filing, payeeAddress: e.target.value, error: undefined })} />
                        <button type="button" className="btn btn-secondary" onClick={() => void saveFiling(w)}>儲存</button>
                        <button type="button" className="btn btn-link" onClick={() => setFiling(null)}>取消</button>
                        {filing.error && <span className="field-error" role="alert">{filing.error}</span>}
                      </span>
                    );
                  })()}
                  {w.status === "pending" && <button type="button" className="btn btn-link" onClick={() => void remove(w)}>刪除</button>}
                  {w.status === "posted" &&
                    (voiding?.id === w.id ? (
                      <span className="quick-void">
                        <input className="input" aria-label="作廢原因" placeholder="作廢原因（必填）" value={voiding.reason} autoFocus onChange={(e) => setVoiding({ id: w.id, reason: e.target.value })} />
                        <button type="button" className="btn btn-secondary" disabled={!voiding.reason.trim()} onClick={() => void doVoid(w, voiding.reason.trim())}>確定作廢</button>
                        <button type="button" className="btn btn-link" onClick={() => setVoiding(null)}>取消</button>
                      </span>
                    ) : (
                      <button type="button" className="btn btn-link" onClick={() => setVoiding({ id: w.id, reason: "" })}>作廢</button>
                    ))}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {summary && summary.rows.length > 0 && (
        <section aria-labelledby="wh-summary-title" className="ar-page">
          <h2 id="wh-summary-title" className="quick-recent-title">{summary.year - 1911} 年度扣免繳彙總（依所得人）</h2>
          <table className="journal-table" aria-label="年度彙總">
            <thead>
              <tr>
                <th scope="col">所得人</th>
                <th scope="col">格式</th>
                <th scope="col" className="amount">筆數</th>
                <th scope="col" className="amount">給付總額</th>
                <th scope="col" className="amount">扣繳稅額</th>
                <th scope="col" className="amount">給付淨額</th>
                <th scope="col" className="amount">代扣補充保費</th>
              </tr>
            </thead>
            <tbody>
              {summary.rows.map((r) => (
                <tr key={`${r.payeeIdMasked}-${r.formatCode}`}>
                  <td>{r.payeeName}（{r.payeeIdMasked}）</td>
                  <td>{r.formatCode}</td>
                  <td className="amount">{r.payments}</td>
                  <td className="amount">{formatNtd(r.gross)}</td>
                  <td className="amount">{formatNtd(r.tax)}</td>
                  <td className="amount">{formatNtd(subtract(r.gross, r.tax))}</td>
                  <td className="amount">{formatNtd(r.nhi)}</td>
                </tr>
              ))}
            </tbody>
          </table>

          <form className="card ar-form" noValidate aria-label="年度扣繳媒體檔" onSubmit={(e) => { e.preventDefault(); void downloadMedia(); }}>
            <h3 className="quick-recent-title">{summary.year - 1911} 年度扣繳媒體檔（.U8）</h3>
            <p className="shell-empty">
              依財政部「綜合所得稅資料電子申報作業要點」格式產生，申報前請先在「各類所得憑單資料電子申報系統」檢核。給付淨額＝給付總額－扣繳稅額，補充保費不在憑單上。
            </p>
            <div className="ar-grid">
              <SelectField label="稽徵機關" value={media.taxOfficeCode} onValueChange={(v) => setMedia({ ...media, taxOfficeCode: v })}
                options={[{ value: "", label: "請選擇公司所在地的分局或稽徵所" }, ...(codes?.taxOffices ?? []).map((o) => ({ value: o.code, label: `${o.code} ${o.name}` }))]} />
              <TextField label="扣繳單位稅籍編號（選填）" value={media.unitTaxRegNo} onValueChange={(v) => setMedia({ ...media, unitTaxRegNo: v.toUpperCase() })} maxLength={9}
                hint={company?.taxRegNo ? `空白時用公司資料的 ${company.taxRegNo}。` : "9 碼，空白時不填。"} />
              <TextField label="聯絡人" value={media.contactName} onValueChange={(v) => setMedia({ ...media, contactName: v })} maxLength={20} required />
              <TextField label="聯絡電話" value={media.contactPhone} onValueChange={(v) => setMedia({ ...media, contactPhone: v })} maxLength={15} required />
              <TextField label="電子郵件（選填）" value={media.contactEmail} onValueChange={(v) => setMedia({ ...media, contactEmail: v })} maxLength={30} />
            </div>
            <fieldset className="journal-types">
              <legend className="field-label">憑單填發方式</legend>
              {ISSUE_METHODS.map((m) => (
                <label key={m.value} className="segment">
                  <input type="radio" name="wh-issue" checked={media.issueMethod === m.value} onChange={() => setMedia({ ...media, issueMethod: m.value })} />
                  {m.label}
                </label>
              ))}
            </fieldset>
            {mediaProblems.length > 0 && (
              <Notice tone="warning">
                媒體檔還不能產生，請先處理：
                <ul>{mediaProblems.map((p, i) => <li key={i}>{p.message}</li>)}</ul>
              </Notice>
            )}
            <div className="journal-actions">
              <span className="shell-spacer" />
              <button type="submit" className="btn btn-primary">下載媒體檔</button>
            </div>
          </form>
        </section>
      )}
    </div>
  );
}
