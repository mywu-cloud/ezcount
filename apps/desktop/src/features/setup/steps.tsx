import { useEffect, useState, type ReactNode } from "react";
import { ApiError, request } from "../../api/http";
import type { Account, Company, JournalEntry, OrgType, Role, SignedIn, User, VatType } from "../../api/types";
import { isZero, parseAmount, subtract, sum, formatNtd } from "../../lib/money";
import { formatRoc, formatRocMonth, parseMonthInput } from "../../lib/rocDate";
import { taxIdError } from "../../lib/taxId";
import { useSession } from "../../session/session";
import { Notice, SelectField, TextField } from "../../ui/Form";
import type { StepProps } from "./SetupWizard";
import { ImportBackupForm } from "../backup/ImportBackupForm";

/** Enter submits through the footer's primary button (implicit submission clicks it). */
function StepForm({ children }: { children: ReactNode }) {
  return (
    <form className="wizard-form" noValidate onSubmit={(e) => e.preventDefault()}>
      {children}
    </form>
  );
}

const TRIAL_LIMITS = [
  "可建立 1 家公司、最多 3 位使用者。",
  "可建立 20 筆交易紀錄（傳票、簡易記帳與各種單據）；期初開帳、會計科目、客戶廠商等主檔不計入。",
  "報表可以查詢、列印與匯出，PDF 右下角會加上「小帳房 試用版」浮水印。",
  "輸入正式授權後即解除限制，現有資料完整保留。",
];

// ───────────────────────────── 1 安裝並選模式

export function ModeStep({ edition, footer }: StepProps) {
  const trial = edition === "trial";
  return (
    <StepForm>
      <p>歡迎使用小帳房！接下來幾個步驟會帶您建立管理員、公司資料與會計科目，大約需要 10 分鐘。</p>
      {trial && (
        <div className="card wizard-subtle">
          <h2 className="wizard-section-title">您正在使用試用版</h2>
          <ul className="wizard-list">
            {TRIAL_LIMITS.map((t) => (
              <li key={t}>{t}</li>
            ))}
          </ul>
        </div>
      )}
      <fieldset className="wizard-fieldset">
        <legend className="field-label">使用模式</legend>
        <label className="choice">
          <input type="radio" name="mode" checked readOnly />
          <span>
            <span className="choice-title">單機</span>
            <span className="choice-desc">資料存在這台電腦，一次一人使用，不需要網路。</span>
          </span>
        </label>
        <label className="choice">
          <input type="radio" name="mode" disabled />
          <span>
            <span className="choice-title">多人連線（主機／用戶端）</span>
            <span className="choice-desc">{trial ? "試用版固定使用單機模式；購買商務版以上授權後可改為多人連線。" : "多人連線將於之後的版本提供。"}</span>
          </span>
        </label>
      </fieldset>
      {footer({ onNext: () => true, nextLabel: "開始設定" })}
    </StepForm>
  );
}

// ───────────────────────────── 2 建立系統管理員

export function AdminStep({ update, footer }: StepProps) {
  const { session, signIn } = useSession();
  const [form, setForm] = useState({ username: "", displayName: "", email: "", password: "", confirm: "" });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const set = (k: keyof typeof form) => (v: string) => setForm((f) => ({ ...f, [k]: v }));

  if (session) {
    return (
      <StepForm>
        <Notice tone="success">系統管理員「{session.user.displayName}」已建立。</Notice>
        {footer({ onNext: () => true })}
      </StepForm>
    );
  }

  const onNext = async () => {
    const e: Record<string, string> = {};
    if (form.username.trim().length < 3) e.username = "帳號至少 3 個字元。";
    if (!form.displayName.trim()) e.displayName = "請輸入姓名，例如「王小明」。";
    if (form.password.length < 8) e.password = "密碼至少 8 個字元。";
    else if (form.password !== form.confirm) e.confirm = "兩次輸入的密碼不一致，請重新輸入。";
    setErrors(e);
    if (Object.keys(e).length) return false;
    try {
      const { data } = await request<SignedIn>("/setup/admin", {
        body: { username: form.username.trim(), displayName: form.displayName.trim(), email: form.email.trim() || null, password: form.password },
      });
      signIn(data);
      update({ userId: data.user.id });
      return true;
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        setErrors(Object.fromEntries(Object.entries(err.fieldErrors).map(([k, v]) => [k, v[0]])));
        return false;
      }
      throw err;
    }
  };

  return (
    <StepForm>
      <div className="wizard-grid">
        <TextField label="帳號" value={form.username} onValueChange={set("username")} error={errors.username} autoComplete="username" hint="登入時使用，至少 3 個字元。" required autoFocus />
        <TextField label="姓名" value={form.displayName} onValueChange={set("displayName")} error={errors.displayName} required />
        <TextField label="電子郵件" type="email" value={form.email} onValueChange={set("email")} error={errors.email} autoComplete="email" />
        <span />
        <TextField label="密碼" type="password" value={form.password} onValueChange={set("password")} error={errors.password} autoComplete="new-password" hint="至少 8 個字元，不可與帳號相同。" required />
        <TextField label="再輸入一次密碼" type="password" value={form.confirm} onValueChange={set("confirm")} error={errors.confirm} autoComplete="new-password" required />
      </div>
      {footer({ onNext, nextLabel: "建立管理員" })}
    </StepForm>
  );
}

// ───────────────────────────── 3 建立公司行號

const ORG_TYPES: { value: OrgType; label: string }[] = [
  { value: "company", label: "公司" },
  { value: "firm", label: "商號（行號）" },
  { value: "professional", label: "執行業務者（事務所、工作室）" },
  { value: "individual", label: "個人" },
];

const needsTaxId = (o: OrgType) => o === "company" || o === "firm";

export function CompanyStep({ progress, update, footer, finish }: StepProps) {
  const c = progress.company;
  const [restoring, setRestoring] = useState(false);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const set = (k: keyof typeof c) => (v: string) => update({ company: { ...c, [k]: v } });

  const checkTaxId = () => {
    const message = c.taxId.trim() === "" && needsTaxId(c.orgType) ? "公司與商號必須輸入統一編號。" : taxIdError(c.taxId);
    setErrors((e) => ({ ...e, taxId: message ?? "" }));
    return message;
  };

  const onNext = () => {
    const e: Record<string, string> = {};
    if (!c.name.trim()) e.name = "請輸入公司名稱（與營業登記相同）。";
    if (!c.shortName.trim()) e.shortName = "請輸入簡稱，最多 20 個字，例如「小明工作室」。";
    else if (c.shortName.trim().length > 20) e.shortName = `簡稱最多 20 個字，目前有 ${c.shortName.trim().length} 個字。`;
    const t = checkTaxId();
    if (t) e.taxId = t;
    if (c.taxRegNo.trim() && !/^\d{9}$/.test(c.taxRegNo.trim())) e.taxRegNo = "稅籍編號必須是 9 位數字。";
    setErrors(e);
    return Object.keys(e).length === 0;
  };

  return (
    <StepForm>
      <div className="wizard-grid">
        <TextField label="公司名稱" value={c.name} onValueChange={set("name")} error={errors.name} required autoFocus />
        <TextField label="簡稱" value={c.shortName} onValueChange={set("shortName")} error={errors.shortName} hint="顯示在狀態列與公司切換選單。" required />
        <SelectField label="組織型態" value={c.orgType} onValueChange={(v) => update({ company: { ...c, orgType: v as OrgType } })} options={ORG_TYPES} required />
        <TextField
          label="統一編號"
          value={c.taxId}
          onValueChange={set("taxId")}
          onBlur={checkTaxId}
          error={errors.taxId || null}
          inputMode="numeric"
          maxLength={10}
          required={needsTaxId(c.orgType)}
          hint="8 碼數字。"
        />
        <TextField label="稅籍編號" value={c.taxRegNo} onValueChange={set("taxRegNo")} error={errors.taxRegNo} inputMode="numeric" hint="9 碼數字，沒有可不填。" />
        <TextField label="負責人" value={c.ownerName} onValueChange={set("ownerName")} />
        <TextField label="電話" value={c.phone} onValueChange={set("phone")} type="tel" />
        <TextField label="營業地址" value={c.address} onValueChange={set("address")} />
      </div>
      {!progress.companyId && (
        <div className="card wizard-subtle">
          <h2 className="wizard-section-title">換電腦？從備份檔還原</h2>
          <p>
            選擇在原電腦「備份與還原」下載的備份檔，輸入當時的備份密碼，就會帶回公司資料、科目與所有帳，不必再走後面的步驟。其他同事的帳號不在備份裡，還原後請到「使用者與權限」重新新增。
          </p>
          {restoring ? (
            <ImportBackupForm<Company> url="/companies/import" submitLabel="從備份檔還原" onDone={(company) => finish(company.id)} />
          ) : (
            <div className="wizard-actions">
              <button type="button" className="btn btn-secondary" onClick={() => setRestoring(true)}>選擇備份檔…</button>
            </div>
          )}
        </div>
      )}
      {footer({ onNext })}
    </StepForm>
  );
}

// ───────────────────────────── 4 會計基本設定

const VAT_TYPES: { value: VatType; label: string }[] = [
  { value: "general_401", label: "一般稅額計算（401 申報）" },
  { value: "mixed_403", label: "兼營應稅與免稅（403 申報）" },
  { value: "small", label: "小規模營業人（查定課徵）" },
  { value: "exempt", label: "免辦營業登記或免稅" },
];

const MONTHS = Array.from({ length: 12 }, (_, i) => ({ value: String(i + 1), label: `${i + 1} 月` }));

export function AccountingStep({ progress, update, footer }: StepProps) {
  const { call } = useSession();
  const s = progress.settings;
  const [errors, setErrors] = useState<Record<string, string>>({});
  const set = (patch: Partial<typeof s>) => update({ settings: { ...s, ...patch } });

  const onNext = async () => {
    const e: Record<string, string> = {};
    const month = parseMonthInput(s.startMonth);
    if (!month) e.startMonth = "請輸入啟用月份，例如 115/01（民國年）或 2026-01。";
    if (!s.singleUser) e.singleUser = "請選擇是否只有您一個人記帳。";
    setErrors(e);
    if (Object.keys(e).length) return false;

    const c = progress.company;
    const body = {
      name: c.name.trim(),
      shortName: c.shortName.trim(),
      taxId: c.taxId.trim() || null,
      taxRegNo: c.taxRegNo.trim() || null,
      orgType: c.orgType,
      vatType: s.vatType,
      ownerName: c.ownerName.trim() || null,
      phone: c.phone.trim() || null,
      address: c.address.trim() || null,
      fiscalStartMonth: Number(s.fiscalStartMonth),
      startPeriod: month,
      // 職能分離 (decisions B1): a one-person company must approve its own entries.
      enforceSeparationOfDuties: s.singleUser === "no",
    };
    try {
      const { data } = progress.companyId
        ? await call<Company>(`/companies/${progress.companyId}`, { method: "PUT", body, ifMatch: `"${progress.companyVersion}"` })
        : await call<Company>("/companies", { body });
      update({ companyId: data.id, companyVersion: data.version });
      return true;
    } catch (err) {
      if (err instanceof ApiError && Object.keys(err.fieldErrors).length) {
        const step3 = ["name", "shortName", "taxId", "taxRegNo", "orgType", "ownerName", "phone", "address"];
        const own: Record<string, string> = {};
        const other: string[] = [];
        for (const [k, v] of Object.entries(err.fieldErrors)) {
          if (k === "startPeriod") own.startMonth = v[0];
          else if (k === "vatType" || k === "fiscalStartMonth") own[k] = v[0];
          else if (step3.includes(k)) other.push(v[0]);
        }
        if (other.length) own.company = `第 3 步的公司資料需要修正：${other.join(" ")}`;
        setErrors(own);
        return false;
      }
      throw err;
    }
  };

  const month = parseMonthInput(s.startMonth);
  return (
    <StepForm>
      {errors.company && <Notice tone="danger">{errors.company}</Notice>}
      <div className="wizard-grid">
        <SelectField label="營業稅類型" value={s.vatType} onValueChange={(v) => set({ vatType: v as VatType })} options={VAT_TYPES} error={errors.vatType} required />
        <SelectField label="會計年度起始月" value={s.fiscalStartMonth} onValueChange={(v) => set({ fiscalStartMonth: v })} options={MONTHS} error={errors.fiscalStartMonth} hint="多數公司為 1 月（曆年制）。" />
        <TextField
          label="啟用月份"
          value={s.startMonth}
          onValueChange={(v) => set({ startMonth: v })}
          onBlur={() => month && set({ startMonth: formatRocMonth(month) })}
          error={errors.startMonth}
          hint="民國年／月，例如 115/01；也可輸入西元 2026-01。"
          required
        />
      </div>
      <fieldset className="wizard-fieldset" aria-invalid={!!errors.singleUser}>
        <legend className="field-label">只有您一個人記帳嗎？</legend>
        <label className="choice">
          <input type="radio" name="single" checked={s.singleUser === "yes"} onChange={() => set({ singleUser: "yes" })} />
          <span>
            <span className="choice-title">是，只有我一個人</span>
            <span className="choice-desc">關閉職能分離：您可以審核並過帳自己輸入的傳票。</span>
          </span>
        </label>
        <label className="choice">
          <input type="radio" name="single" checked={s.singleUser === "no"} onChange={() => set({ singleUser: "no" })} />
          <span>
            <span className="choice-title">不是，還有其他人</span>
            <span className="choice-desc">開啟職能分離：傳票必須由輸入者以外的人審核。之後可在公司設定變更。</span>
          </span>
        </label>
        {errors.singleUser && (
          <p className="field-error" role="alert">
            {errors.singleUser}
          </p>
        )}
      </fieldset>
      {footer({ onNext, nextLabel: progress.companyId ? "儲存並繼續" : "建立公司" })}
    </StepForm>
  );
}

// ───────────────────────────── 5 版本與科目表

const EDITION_NAMES = { trial: "試用版", personal: "個人版", business: "商務版", pro: "專業版" } as const;

export function TemplateStep({ progress, edition, update, footer }: StepProps) {
  const { call } = useSession();
  const template = progress.template ?? (needsTaxId(progress.company.orgType) ? "company" : "freelancer");

  const onNext = async () => {
    if (progress.templateImported) return true;
    try {
      await call(`/companies/${progress.companyId}/accounts/import-template`, { body: { template } });
    } catch (err) {
      // Already has accounts (e.g. imported before 儲存並稍後繼續): keep them.
      if (!(err instanceof ApiError && err.code === "ACCOUNTS_NOT_EMPTY")) throw err;
    }
    update({ template, templateImported: true });
    return true;
  };

  return (
    <StepForm>
      <p>
        目前版本：<strong>{EDITION_NAMES[edition]}</strong>
        {edition === "trial" && "（之後輸入授權即可升級，資料不需重建）"}
      </p>
      {progress.templateImported ? (
        <Notice tone="success">已套用「{progress.template === "freelancer" ? "自由工作者" : "公司／商號"}」科目表。</Notice>
      ) : (
        <fieldset className="wizard-fieldset">
          <legend className="field-label">選擇科目表範本</legend>
          <label className="choice">
            <input type="radio" name="template" checked={template === "company"} onChange={() => update({ template: "company" })} />
            <span>
              <span className="choice-title">公司／商號</span>
              <span className="choice-desc">完整的資產、負債、權益、收入、成本與費用科目，適合有進銷貨的營業人。</span>
            </span>
          </label>
          <label className="choice">
            <input type="radio" name="template" checked={template === "freelancer"} onChange={() => update({ template: "freelancer" })} />
            <span>
              <span className="choice-title">自由工作者</span>
              <span className="choice-desc">精簡的收入與費用科目，適合接案、執行業務者。</span>
            </span>
          </label>
        </fieldset>
      )}
      {footer({ onNext, nextLabel: progress.templateImported ? "下一步" : "套用科目表" })}
    </StepForm>
  );
}

// ───────────────────────────── 6 期初開帳（可跳過）

interface OpeningLine {
  key: number;
  accountId: string;
  debit: string;
  credit: string;
}

let lineKey = 0;
const emptyLine = (): OpeningLine => ({ key: ++lineKey, accountId: "", debit: "", credit: "" });

export function OpeningStep({ progress, update, footer }: StepProps) {
  const { call } = useSession();
  const [accounts, setAccounts] = useState<Account[] | null>(null);
  const [lines, setLines] = useState<OpeningLine[]>(() => [emptyLine(), emptyLine()]);
  const [problem, setProblem] = useState<string | null>(null);
  const [entryId, setEntryId] = useState<string | null>(null);
  const cid = progress.companyId!;
  const month = parseMonthInput(progress.settings.startMonth)!;
  const entryDate = `${month}-01`;

  useEffect(() => {
    if (progress.opening !== "todo") return;
    let cancelled = false;
    call<Account[]>(`/companies/${cid}/accounts?postable=true`).then(
      ({ data }) => !cancelled && setAccounts(data),
      () => !cancelled && setAccounts([]),
    );
    return () => {
      cancelled = true;
    };
  }, [call, cid, progress.opening]);

  const skip = (
    <button type="button" className="btn btn-secondary" onClick={() => update({ opening: "skipped", step: progress.step + 1 })}>
      跳過，之後再開帳
    </button>
  );

  if (progress.opening !== "todo") {
    return (
      <StepForm>
        <Notice tone={progress.opening === "done" ? "success" : "info"}>
          {progress.opening === "done" ? progress.openingNote : "已跳過期初開帳。之後可到「傳票」以期初類別輸入。"}
        </Notice>
        {footer({ onNext: () => true })}
      </StepForm>
    );
  }

  const parsed = lines.map((l) => ({ ...l, d: parseAmount(l.debit), c: parseAmount(l.credit) }));
  const totalDebit = sum(parsed.map((l) => l.d));
  const totalCredit = sum(parsed.map((l) => l.c));
  const difference = subtract(totalDebit, totalCredit);
  const setLine = (key: number, patch: Partial<OpeningLine>) => setLines((ls) => ls.map((l) => (l.key === key ? { ...l, ...patch } : l)));

  const onNext = async () => {
    const used = parsed.filter((l) => l.accountId || l.debit.trim() || l.credit.trim());
    let message: string | null = null;
    if (used.length < 2) message = "請至少輸入 2 列期初餘額；沒有資料可以按「跳過，之後再開帳」。";
    for (const [i, l] of used.entries()) {
      if (message) break;
      if (!l.accountId) message = `第 ${i + 1} 列請選擇科目。`;
      else if ((l.debit.trim() && !l.d) || (l.credit.trim() && !l.c)) message = `第 ${i + 1} 列的金額格式不正確，請輸入數字，最多 2 位小數。`;
      else if ((l.d && l.c) || (!l.d && !l.c)) message = `第 ${i + 1} 列請在借方或貸方擇一輸入金額。`;
      else if ((l.d ?? l.c)!.startsWith("-")) message = `第 ${i + 1} 列的金額不可為負數。`;
    }
    if (!message && !isZero(difference)) message = `借貸不平衡，差額 ${formatNtd(difference)}，請調整後再儲存。`;
    setProblem(message);
    if (message) return false;

    const body = {
      entryDate,
      entryType: "opening",
      memo: "期初開帳",
      lines: used.map((l) => ({ accountId: l.accountId, debit: l.d ?? "0.00", credit: l.c ?? "0.00" })),
    };
    const base = `/companies/${cid}/journal-entries`;
    // Re-running after a failure continues the same entry instead of creating another one.
    let entry: JournalEntry;
    if (entryId) {
      const current = (await call<JournalEntry>(`${base}/${entryId}`)).data;
      entry = current.status === "draft" ? (await call<JournalEntry>(`${base}/${entryId}`, { method: "PUT", body, ifMatch: `"${current.version}"` })).data : current;
    } else {
      entry = (await call<JournalEntry>(base, { body })).data;
      setEntryId(entry.id);
    }
    if (entry.status === "draft") entry = (await call<JournalEntry>(`${base}/${entry.id}/submit`, { method: "POST" })).data;

    let note: string;
    if (progress.settings.singleUser === "yes") {
      if (entry.status === "pending" && !entry.approvedBy) entry = (await call<JournalEntry>(`${base}/${entry.id}/approve`, { method: "POST" })).data;
      if (entry.status === "pending") entry = (await call<JournalEntry>(`${base}/${entry.id}/post`, { method: "POST" })).data;
      note = `期初開帳已過帳（傳票 ${entry.entryNo}，日期 ${formatRoc(entryDate)}，借貸各 ${formatNtd(totalDebit)}）。`;
    } else {
      note = `期初開帳已送出審核（日期 ${formatRoc(entryDate)}，借貸各 ${formatNtd(totalDebit)}）。職能分離開啟中，請由另一位有審核權限的同事審核後過帳。`;
    }
    update({ opening: "done", openingNote: note });
    return true;
  };

  const options = [
    { value: "", label: "選擇科目…" },
    ...(accounts ?? []).map((a) => ({ value: a.id, label: `${a.code} ${a.name}` })),
  ];

  return (
    <StepForm>
      <p>
        開帳日期：<strong>{formatRoc(entryDate)}</strong>（啟用月份第一天）。請輸入各科目在這天之前的餘額。
      </p>
      {problem && <Notice tone="danger">{problem}</Notice>}
      <table className="opening-table">
        <thead>
          <tr>
            <th scope="col">科目</th>
            <th scope="col" className="amount">借方</th>
            <th scope="col" className="amount">貸方</th>
            <th scope="col">
              <span className="visually-hidden">刪除</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {lines.map((l, i) => (
            <tr key={l.key}>
              <td>
                <select className="input" aria-label={`第 ${i + 1} 列科目`} value={l.accountId} onChange={(e) => setLine(l.key, { accountId: e.target.value })} disabled={!accounts}>
                  {options.map((o) => (
                    <option key={o.value} value={o.value}>
                      {o.label}
                    </option>
                  ))}
                </select>
              </td>
              <td>
                <input className="input amount" aria-label={`第 ${i + 1} 列借方`} inputMode="decimal" value={l.debit} onChange={(e) => setLine(l.key, { debit: e.target.value })} />
              </td>
              <td>
                <input className="input amount" aria-label={`第 ${i + 1} 列貸方`} inputMode="decimal" value={l.credit} onChange={(e) => setLine(l.key, { credit: e.target.value })} />
              </td>
              <td>
                <button type="button" className="btn btn-link" aria-label={`刪除第 ${i + 1} 列`} disabled={lines.length <= 2} onClick={() => setLines((ls) => ls.filter((x) => x.key !== l.key))}>
                  刪除
                </button>
              </td>
            </tr>
          ))}
        </tbody>
        <tfoot>
          <tr>
            <th scope="row">合計</th>
            <td className="amount">{formatNtd(totalDebit)}</td>
            <td className="amount">{formatNtd(totalCredit)}</td>
            <td />
          </tr>
        </tfoot>
      </table>
      <button type="button" className="btn btn-dashed" onClick={() => setLines((ls) => [...ls, emptyLine()])}>
        ＋ 新增一列
      </button>
      <Notice tone={isZero(difference) ? "success" : "warning"}>
        {isZero(difference) ? (isZero(totalDebit) ? "尚未輸入金額。" : "借貸平衡，可以儲存。") : `借貸差額 ${formatNtd(difference)}，平衡後才能儲存。`}
      </Notice>
      {footer({ onNext, nextLabel: "儲存期初並繼續", extra: skip })}
    </StepForm>
  );
}

// ───────────────────────────── 7 建立使用者

const TRIAL_MAX_USERS = 3;

export function UsersStep({ progress, edition, update, footer }: StepProps) {
  const { call } = useSession();
  const [total, setTotal] = useState<number | null>(null);
  const [form, setForm] = useState({ username: "", displayName: "", password: "" });
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const set = (k: keyof typeof form) => (v: string) => setForm((f) => ({ ...f, [k]: v }));

  useEffect(() => {
    let cancelled = false;
    call<User[]>("/users").then(({ data }) => !cancelled && setTotal(data.length), () => !cancelled && setTotal(null));
    return () => {
      cancelled = true;
    };
  }, [call, progress.users.length]);

  const remaining = edition === "trial" && total !== null ? Math.max(0, TRIAL_MAX_USERS - total) : null;

  const add = async () => {
    const e: Record<string, string> = {};
    if (form.username.trim().length < 3) e.username = "帳號至少 3 個字元。";
    if (!form.displayName.trim()) e.displayName = "請輸入姓名。";
    if (form.password.length < 8) e.password = "臨時密碼至少 8 個字元。";
    setErrors(e);
    setMessage(null);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const { data } = await call<User>("/users", {
        body: { username: form.username.trim(), displayName: form.displayName.trim(), password: form.password },
      });
      update({ users: [...progress.users, { id: data.id, username: data.username, displayName: data.displayName }] });
      setForm({ username: "", displayName: "", password: "" });
      setMessage(`已建立「${data.displayName}」，請把帳號與臨時密碼交給對方。`);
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
    <StepForm>
      {remaining !== null && (
        <Notice tone={remaining === 0 ? "warning" : "info"}>
          試用版最多 {TRIAL_MAX_USERS} 位使用者（含您），{remaining === 0 ? "已達上限。" : `還可新增 ${remaining} 位。`}
        </Notice>
      )}
      {progress.users.length > 0 && (
        <ul className="wizard-list" aria-label="已建立的使用者">
          {progress.users.map((u) => (
            <li key={u.id}>
              {u.displayName}（{u.username}）
            </li>
          ))}
        </ul>
      )}
      {message && <Notice>{message}</Notice>}
      {remaining !== 0 && (
        <div className="card wizard-subtle">
          <h2 className="wizard-section-title">新增使用者</h2>
          <div className="wizard-grid">
            <TextField label="帳號" value={form.username} onValueChange={set("username")} error={errors.username} autoComplete="off" required />
            <TextField label="姓名" value={form.displayName} onValueChange={set("displayName")} error={errors.displayName} required />
            <TextField label="臨時密碼" type="password" value={form.password} onValueChange={set("password")} error={errors.password} autoComplete="new-password" hint="對方第一次登入時必須更改。" required />
          </div>
          <div className="wizard-actions">
            <button type="button" className="btn btn-secondary" disabled={busy} onClick={() => void add()}>
              ＋ 新增使用者
            </button>
          </div>
        </div>
      )}
      {footer({ onNext: () => true, nextLabel: progress.users.length ? "下一步" : "略過，只有我使用" })}
    </StepForm>
  );
}

// ───────────────────────────── 8 指派資料範圍

interface Assignment {
  roleId: string;
  approveLimit: string;
  canViewSensitive: boolean;
  version: number | null;
}

const ACCOUNTANT_ROLE = "0193a000-0000-7000-8000-000000000003";

export function AssignStep({ progress, footer }: StepProps) {
  const { call, session } = useSession();
  const cid = progress.companyId!;
  const [roles, setRoles] = useState<Role[]>([]);
  const [users, setUsers] = useState<User[] | null>(null);
  const [assignments, setAssignments] = useState<Record<string, Assignment>>({});
  const [errors, setErrors] = useState<Record<string, string>>({});

  useEffect(() => {
    let cancelled = false;
    Promise.all([call<Role[]>("/roles"), call<User[]>("/users")]).then(([r, u]) => {
      if (cancelled) return;
      const others = u.data.filter((x) => x.id !== session?.user.id);
      setRoles(r.data);
      setUsers(others);
      setAssignments(
        Object.fromEntries(
          others.map((x) => {
            const existing = x.companies.find((c) => c.companyId === cid);
            return [
              x.id,
              existing
                ? { roleId: existing.roleId, approveLimit: existing.approveLimit ?? "", canViewSensitive: existing.canViewSensitive, version: existing.version }
                : { roleId: ACCOUNTANT_ROLE, approveLimit: "", canViewSensitive: false, version: null },
            ];
          }),
        ),
      );
    });
    return () => {
      cancelled = true;
    };
  }, [call, cid, session?.user.id]);

  const set = (id: string, patch: Partial<Assignment>) => setAssignments((a) => ({ ...a, [id]: { ...a[id], ...patch } }));

  const onNext = async () => {
    const e: Record<string, string> = {};
    for (const [id, a] of Object.entries(assignments)) {
      if (a.approveLimit.trim() && !parseAmount(a.approveLimit)) e[id] = "請輸入金額，最多 2 位小數；不限金額請留空。";
      else if (a.approveLimit.trim().startsWith("-")) e[id] = "單筆審核上限不可為負數。";
    }
    setErrors(e);
    if (Object.keys(e).length) return false;
    for (const [id, a] of Object.entries(assignments)) {
      const { data } = await call<{ version: number }>(`/users/${id}/companies/${cid}`, {
        method: "PUT",
        ifMatch: a.version === null ? null : `"${a.version}"`,
        body: { roleId: a.roleId, approveLimit: a.approveLimit.trim() ? parseAmount(a.approveLimit) : null, canViewSensitive: a.canViewSensitive },
      });
      set(id, { version: data.version });
    }
    return true;
  };

  const roleOptions = roles.map((r) => ({ value: r.id, label: r.name }));

  return (
    <StepForm>
      {users === null ? (
        <p>載入中…</p>
      ) : users.length === 0 ? (
        <p>目前只有您一位使用者，您是「{progress.company.shortName}」的系統管理員，可以使用所有功能。</p>
      ) : (
        <table className="opening-table">
          <thead>
            <tr>
              <th scope="col">使用者</th>
              <th scope="col">角色</th>
              <th scope="col">單筆審核上限</th>
              <th scope="col">可看敏感欄位</th>
            </tr>
          </thead>
          <tbody>
            {users.map((u) => {
              const a = assignments[u.id];
              if (!a) return null;
              return (
                <tr key={u.id}>
                  <th scope="row">{u.displayName}</th>
                  <td>
                    <select className="input" aria-label={`${u.displayName} 的角色`} value={a.roleId} onChange={(e) => set(u.id, { roleId: e.target.value })}>
                      {roleOptions.map((o) => (
                        <option key={o.value} value={o.value}>
                          {o.label}
                        </option>
                      ))}
                    </select>
                  </td>
                  <td>
                    <input
                      className="input amount"
                      aria-label={`${u.displayName} 的單筆審核上限`}
                      aria-invalid={!!errors[u.id]}
                      inputMode="decimal"
                      placeholder="不限"
                      value={a.approveLimit}
                      onChange={(e) => set(u.id, { approveLimit: e.target.value })}
                    />
                    {errors[u.id] && (
                      <p className="field-error" role="alert">
                        {errors[u.id]}
                      </p>
                    )}
                  </td>
                  <td>
                    <input type="checkbox" className="checkbox" aria-label={`${u.displayName} 可看敏感欄位`} checked={a.canViewSensitive} onChange={(e) => set(u.id, { canViewSensitive: e.target.checked })} />
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      {footer({ onNext, nextLabel: "完成設定" })}
    </StepForm>
  );
}
