import { useCallback, useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { Partner, PartnerKind } from "../../api/types";
import { taxIdError } from "../../lib/taxId";
import { useSession } from "../../session/session";
import { Notice, SelectField, TextField } from "../../ui/Form";
import "../journal/journal.css";
import "./receivables.css";

const KINDS: { value: PartnerKind; label: string }[] = [
  { value: "customer", label: "客戶" },
  { value: "vendor", label: "廠商" },
  { value: "both", label: "客戶兼廠商" },
];

interface Form {
  id: string | null;
  version: number;
  kind: PartnerKind;
  name: string;
  taxId: string;
  contact: string;
  phone: string;
  email: string;
  address: string;
  terms: string;
  isActive: boolean;
}

const empty = (): Form => ({
  id: null, version: 0, kind: "customer", name: "", taxId: "", contact: "", phone: "", email: "", address: "", terms: "30", isActive: true,
});

/** 客戶與廠商主檔 (master data: not a trial record; deactivate instead of deleting). */
export function CustomerList({ companyId }: { companyId: string }) {
  const { call } = useSession();
  const base = `/companies/${companyId}/partners`;
  const [partners, setPartners] = useState<Partner[] | null>(null);
  const [showInactive, setShowInactive] = useState(false);
  const [form, setForm] = useState<Form | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [message, setMessage] = useState<{ tone: "success" | "danger"; text: string } | null>(null);
  const [busy, setBusy] = useState(false);

  const load = useCallback(
    () => call<Partner[]>(`${base}${showInactive ? "?includeInactive=true" : ""}`).then(({ data }) => setPartners(data), (err) => setMessage({ tone: "danger", text: describe(err) })),
    [call, base, showInactive],
  );
  useEffect(() => void load(), [load]);

  const edit = (p: Partner) =>
    setForm({
      id: p.id, version: p.version, kind: p.kind, name: p.name, taxId: p.taxId ?? "", contact: p.contact ?? "", phone: p.phone ?? "",
      email: p.email ?? "", address: p.address ?? "", terms: String(p.paymentTermsDays), isActive: p.isActive,
    });

  const save = async () => {
    if (!form) return;
    const e: Record<string, string> = {};
    if (!form.name.trim()) e.name = "請輸入名稱。";
    const t = taxIdError(form.taxId);
    if (t) e.taxId = t;
    if (!/^\d{1,3}$/.test(form.terms.trim()) || Number(form.terms) > 365) e.paymentTermsDays = "收款天數請輸入 0 到 365，例如月結 30 天填 30。";
    setErrors(e);
    if (Object.keys(e).length) return;
    setBusy(true);
    try {
      const body = {
        kind: form.kind, name: form.name.trim(), taxId: form.taxId.trim() || null, contact: form.contact.trim() || null,
        phone: form.phone.trim() || null, email: form.email.trim() || null, address: form.address.trim() || null,
        paymentTermsDays: Number(form.terms), isActive: form.isActive,
      };
      const { data } = form.id
        ? await call<Partner>(`${base}/${form.id}`, { method: "PUT", body, ifMatch: `"${form.version}"` })
        : await call<Partner>(base, { body });
      setMessage({ tone: "success", text: `已儲存「${data.name}」。` });
      setForm(null);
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

  const set = (k: keyof Form) => (v: string) => setForm((f) => (f ? { ...f, [k]: v } : f));

  return (
    <div className="ar-page">
      <div className="journal-head">
        <h1 className="shell-title">客戶與廠商</h1>
        <span className="shell-spacer" />
        <label className="check">
          <input type="checkbox" checked={showInactive} onChange={(e) => setShowInactive(e.target.checked)} />
          顯示已停用
        </label>
        <button type="button" className="btn btn-primary" onClick={() => { setErrors({}); setForm(empty()); }}>＋ 新增客戶</button>
      </div>
      {message && <Notice tone={message.tone}>{message.text}</Notice>}

      {form && (
        <form className="card ar-form" noValidate onSubmit={(e) => { e.preventDefault(); void save(); }} aria-label={form.id ? "修改往來對象" : "新增往來對象"}>
          <div className="ar-grid">
            <SelectField label="類別" value={form.kind} onValueChange={(v) => setForm({ ...form, kind: v as PartnerKind })} options={KINDS} />
            <TextField label="名稱" value={form.name} onValueChange={set("name")} error={errors.name} required autoFocus />
            <TextField label="統一編號" value={form.taxId} onValueChange={set("taxId")} error={errors.taxId} inputMode="numeric" maxLength={10} hint="個人客戶可不填。" />
            <TextField label="收款天數" value={form.terms} onValueChange={set("terms")} error={errors.paymentTermsDays} inputMode="numeric" hint="從入帳日起算幾天到期，月結 30 天填 30。" />
            <TextField label="聯絡人" value={form.contact} onValueChange={set("contact")} error={errors.contact} />
            <TextField label="電話" value={form.phone} onValueChange={set("phone")} error={errors.phone} type="tel" />
            <TextField label="電子郵件" value={form.email} onValueChange={set("email")} error={errors.email} type="email" />
            <TextField label="地址" value={form.address} onValueChange={set("address")} error={errors.address} />
          </div>
          {form.id && (
            <label className="check">
              <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />
              啟用中（停用後不能再選，但既有帳款與收款單保留）
            </label>
          )}
          <div className="journal-actions">
            <span className="shell-spacer" />
            <button type="button" className="btn btn-link" onClick={() => setForm(null)}>取消</button>
            <button type="submit" className="btn btn-primary" disabled={busy}>儲存</button>
          </div>
        </form>
      )}

      {partners === null ? (
        <p>載入中…</p>
      ) : partners.length === 0 ? (
        <p className="shell-empty">還沒有客戶，按「＋ 新增客戶」建立第一位。</p>
      ) : (
        <table className="journal-table">
          <thead>
            <tr>
              <th scope="col">名稱</th>
              <th scope="col">類別</th>
              <th scope="col">統一編號</th>
              <th scope="col">聯絡人／電話</th>
              <th scope="col" className="amount">收款天數</th>
              <th scope="col"><span className="visually-hidden">操作</span></th>
            </tr>
          </thead>
          <tbody>
            {partners.map((p) => (
              <tr key={p.id}>
                <td>{p.name}{!p.isActive && "（已停用）"}</td>
                <td>{KINDS.find((k) => k.value === p.kind)?.label}</td>
                <td>{p.taxId ?? "—"}</td>
                <td>{[p.contact, p.phone].filter(Boolean).join("／") || "—"}</td>
                <td className="amount">{p.paymentTermsDays} 天</td>
                <td><button type="button" className="btn btn-link" onClick={() => { setErrors({}); edit(p); }}>修改</button></td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));
