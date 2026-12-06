import { useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { Aging, AgingRow } from "../../api/types";
import { formatNtd } from "../../lib/money";
import { formatRoc, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import "../journal/journal.css";
import "./receivables.css";

const COLUMNS: { key: keyof AgingRow; label: string }[] = [
  { key: "current", label: "未到期" },
  { key: "days1To30", label: "逾期 1–30 天" },
  { key: "days31To60", label: "31–60 天" },
  { key: "days61To90", label: "61–90 天" },
  { key: "over90", label: "90 天以上" },
  { key: "total", label: "合計" },
];

const todayRoc = () => {
  const d = new Date();
  return formatRoc(`${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`);
};

/** 應收帳齡分析: open receivables by customer, by days past each customer's payment terms. */
export function AgingReport({ companyId }: { companyId: string }) {
  const { call } = useSession();
  const [asOfText, setAsOfText] = useState(todayRoc);
  const [asOf, setAsOf] = useState(() => parseDateInput(todayRoc())!);
  const [aging, setAging] = useState<Aging | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let cancelled = false;
    setError(null);
    call<Aging>(`/companies/${companyId}/receivables/aging?asOf=${asOf}`).then(
      ({ data }) => !cancelled && setAging(data),
      (err) => !cancelled && setError(err instanceof ApiError ? `${err.title}：${err.detail}` : String(err)),
    );
    return () => {
      cancelled = true;
    };
  }, [call, companyId, asOf]);

  const apply = () => {
    const iso = parseDateInput(asOfText);
    if (!iso) {
      setError("截止日期格式不正確，請輸入民國年月日，例如 115/12/05。");
      return;
    }
    setAsOfText(formatRoc(iso));
    setAsOf(iso);
  };

  return (
    <div className="ar-page">
      <div className="journal-head">
        <h1 className="shell-title">應收帳齡分析</h1>
        <span className="shell-spacer" />
        <div className="ar-filters">
          <div className="field">
            <label className="field-label" htmlFor="aging-asof">截止日期</label>
            <input id="aging-asof" className="input" value={asOfText} onChange={(e) => setAsOfText(e.target.value)} onKeyDown={(e) => e.key === "Enter" && apply()} />
          </div>
          <button type="button" className="btn btn-secondary" onClick={apply}>查詢</button>
        </div>
      </div>
      {error && <Notice tone="danger">{error}</Notice>}
      <p className="shell-empty">單位：新台幣元。逾期天數從入帳日加上客戶的收款天數起算；只計已過帳的收款單。</p>
      {aging && (aging.rows.length === 0 ? (
        <p className="shell-empty">截至 {formatRoc(aging.asOf)} 沒有未收的應收帳款。</p>
      ) : (
        <table className="journal-table" aria-label="應收帳齡">
          <thead>
            <tr>
              <th scope="col">客戶</th>
              <th scope="col" className="amount">收款天數</th>
              {COLUMNS.map((c) => (
                <th key={c.key} scope="col" className="amount">{c.label}</th>
              ))}
            </tr>
          </thead>
          <tbody>
            {aging.rows.map((r) => (
              <tr key={r.partnerId}>
                <th scope="row">{r.partnerName}</th>
                <td className="amount">{r.paymentTermsDays} 天</td>
                {COLUMNS.map((c) => (
                  <td key={c.key} className="amount">{formatNtd(r[c.key] as string)}</td>
                ))}
              </tr>
            ))}
          </tbody>
          <tfoot>
            <tr className="ar-table-total">
              <th scope="row">合計</th>
              <td />
              {COLUMNS.map((c) => (
                <td key={c.key} className="amount">{formatNtd(aging.totals[c.key] as string)}</td>
              ))}
            </tr>
          </tfoot>
        </table>
      ))}
    </div>
  );
}
