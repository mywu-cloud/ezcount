import { useEffect, useState } from "react";
import { ApiError } from "../../api/http";
import type { Account, CompareMode, ReportDocument, ReportQuery, ReportRow } from "../../api/types";
import { saveBlob } from "../../lib/download";
import { formatRoc, parseDateInput } from "../../lib/rocDate";
import { useSession } from "../../session/session";
import { Notice } from "../../ui/Form";
import { REPORT_GROUPS, canCompare, cellText, drillOf, hasCents, isPointInTime, reportUrl, usesAccount } from "./model";
import "../journal/journal.css";
import "./reports.css";

const describe = (err: unknown) => (err instanceof ApiError ? `${err.title}：${err.detail}` : String(err));

interface Props {
  companyId: string;
  query: ReportQuery;
  /** The shell keeps the query, so coming back from a 傳票 shows the same report. */
  onQuery: (q: ReportQuery) => void;
  onOpenEntry: (entryId: string) => void;
}

/**
 * 報表中心 (05-ui-spec.md): reports on the left, conditions on top, a paper-like preview in the
 * middle. Clicking a row with a link opens its 明細分類帳 or its 傳票. PDF and Excel come from
 * the same server-side document, so they show the same figures.
 */
export function ReportsPage({ companyId, query, onQuery, onOpenEntry }: Props) {
  const { call } = useSession();
  const [doc, setDoc] = useState<ReportDocument | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [fromText, setFromText] = useState(query.from ? formatRoc(query.from) : "");
  const [toText, setToText] = useState(query.to ? formatRoc(query.to) : "");

  useEffect(() => {
    call<Account[]>(`/companies/${companyId}/accounts`).then(({ data }) => setAccounts(data), () => setAccounts([]));
  }, [call, companyId]);

  useEffect(() => {
    let cancelled = false;
    setError(null);
    call<ReportDocument>(reportUrl(companyId, query)).then(
      ({ data }) => {
        if (cancelled) return;
        setDoc(data);
        // Show the dates the API chose (fiscal year up to today) when none were given.
        setFromText(formatRoc(data.from));
        setToText(formatRoc(data.to));
      },
      (err) => !cancelled && setError(describe(err)),
    );
    return () => {
      cancelled = true;
    };
  }, [call, companyId, query]);

  const apply = (patch: Partial<ReportQuery> = {}) => {
    const from = isPointInTime(query.name) && query.name === "ar-aging" ? "" : parseDateInput(fromText);
    const to = parseDateInput(toText);
    if (from === null || to === null) {
      setError("日期格式不正確，請輸入民國年月日，例如 115/12/05。");
      return;
    }
    onQuery({ ...query, from, to, ...patch });
  };

  const download = async (format: "pdf" | "xlsx") => {
    if (!doc) return;
    setBusy(true);
    try {
      const { data } = await call<Blob>(reportUrl(companyId, { ...query, from: doc.from, to: doc.to }, format), { asBlob: true });
      saveBlob(data, `${doc.title}-${formatRoc(doc.from).replaceAll("/", "")}-${formatRoc(doc.to).replaceAll("/", "")}.${format}`);
    } catch (err) {
      setError(describe(err));
    } finally {
      setBusy(false);
    }
  };

  const open = (row: ReportRow) => {
    if (!doc) return;
    const drill = drillOf(doc, row);
    if (!drill) return;
    if (drill.kind === "entry") onOpenEntry(drill.entryId);
    else
      onQuery({
        name: "subsidiary-ledger", from: drill.from, to: drill.to, compare: "none", includeZero: false,
        accountId: drill.accountId, partnerId: drill.partnerId,
      });
  };

  const cents = doc ? hasCents(doc) : false;
  const accountOptions = accounts.filter((a) => a.isActive || a.id === query.accountId).sort((a, b) => a.code.localeCompare(b.code));

  return (
    <div className="report-page">
      <nav className="report-nav" aria-label="報表">
        {REPORT_GROUPS.map((g) => (
          <div key={g.title} className="report-nav-group">
            <h2 className="report-nav-title">{g.title}</h2>
            {g.reports.map((r) => (
              <button
                key={r.name}
                type="button"
                className="report-nav-item"
                aria-current={query.name === r.name ? "page" : undefined}
                onClick={() => onQuery({ ...query, name: r.name, accountId: null, partnerId: null, compare: canCompare(r.name) ? query.compare : "none" })}
              >
                {r.label}
              </button>
            ))}
          </div>
        ))}
      </nav>

      <div className="report-main">
        <form
          className="report-conditions"
          onSubmit={(e) => {
            e.preventDefault();
            apply();
          }}
        >
          {query.name !== "ar-aging" && (
            <div className="field">
              <label className="field-label" htmlFor="report-from">{query.name === "balance-sheet" ? "期間起日" : "起日"}</label>
              <input id="report-from" className="input" value={fromText} onChange={(e) => setFromText(e.target.value)} />
            </div>
          )}
          <div className="field">
            <label className="field-label" htmlFor="report-to">{isPointInTime(query.name) ? "截止日期" : "迄日"}</label>
            <input id="report-to" className="input" value={toText} onChange={(e) => setToText(e.target.value)} />
          </div>
          {canCompare(query.name) && (
            <div className="field">
              <label className="field-label" htmlFor="report-compare">比較</label>
              <select
                id="report-compare"
                className="input"
                value={query.compare}
                onChange={(e) => apply({ compare: e.target.value as CompareMode })}
              >
                <option value="none">不比較</option>
                <option value="previous_period">上期</option>
                <option value="previous_year">去年同期</option>
              </select>
            </div>
          )}
          {usesAccount(query.name) && (
            <div className="field">
              <label className="field-label" htmlFor="report-account">科目</label>
              <select
                id="report-account"
                className="input"
                value={query.accountId ?? ""}
                onChange={(e) => apply({ accountId: e.target.value || null })}
              >
                <option value="">全部科目</option>
                {accountOptions.map((a) => (
                  <option key={a.id} value={a.id}>{`${a.code} ${a.name}`}</option>
                ))}
              </select>
            </div>
          )}
          {query.name !== "ar-aging" && (
            <label className="check report-zero">
              <input type="checkbox" checked={query.includeZero} onChange={(e) => apply({ includeZero: e.target.checked })} />
              顯示零餘額
            </label>
          )}
          <button type="submit" className="btn btn-primary">查詢</button>
          <span className="shell-spacer" />
          <button type="button" className="btn btn-secondary" disabled={!doc || busy} onClick={() => void download("xlsx")}>匯出 Excel</button>
          <button type="button" className="btn btn-secondary" disabled={!doc || busy} onClick={() => void download("pdf")}>匯出 PDF</button>
        </form>

        {query.partnerId && (
          <Notice tone="info">
            只顯示一位客戶的分錄。
            <button type="button" className="btn btn-link" onClick={() => apply({ partnerId: null })}>顯示全部</button>
          </Notice>
        )}
        {error && <Notice tone="danger">{error}</Notice>}
        {doc?.balanced === false && (
          <Notice tone="danger">這張報表借貸不平衡，請檢查資料或聯絡技術支援。</Notice>
        )}

        {doc && (
          <article className="report-paper" aria-label={doc.title}>
            <header className="report-paper-head">
              <p className="report-company">{doc.companyName}</p>
              <h1 className="report-title">{doc.title}</h1>
              <p className="report-period">{doc.periodText}</p>
              <p className="report-unit">單位：新台幣元</p>
            </header>
            {doc.rows.length <= 1 && doc.name !== "balance_sheet" && doc.name !== "income_statement" ? (
              <p className="shell-empty">這段期間沒有已過帳的資料。</p>
            ) : (
              <table className="report-table" aria-label={`${doc.title}內容`}>
                <thead>
                  <tr>
                    {doc.columns.map((c) => (
                      <th key={c.key} scope="col" className={c.kind === "text" ? undefined : "amount"}>{c.header}</th>
                    ))}
                  </tr>
                </thead>
                <tbody>
                  {doc.rows.map((row, i) => {
                    const drill = drillOf(doc, row);
                    const spans = row.style === "section" && row.cells.slice(1).every((c) => c.amount == null && !c.text);
                    return (
                      <tr key={i} data-style={row.style}>
                        {(spans ? [row.cells[0]] : row.cells).map((cell, j) => {
                          const column = doc.columns[j];
                          const text = cellText(cell, column, cents);
                          const indent = column.key === "name" ? { paddingInlineStart: `calc(var(--space-2) + ${row.level} * var(--space-4))` } : undefined;
                          const isLink = drill && (cell.amount != null || column.key === "name" || column.key === "entryNo" || (spans && j === 0) || column.key === "partner");
                          return (
                            <td
                              key={j}
                              colSpan={spans ? doc.columns.length : undefined}
                              className={column.kind === "text" ? (column.key === "side" ? "report-side" : undefined) : "amount"}
                              style={indent}
                            >
                              {isLink && text ? (
                                <button
                                  type="button"
                                  className="report-link"
                                  title={drill.kind === "entry" ? "開啟傳票" : "展開明細分類帳"}
                                  onClick={() => open(row)}
                                >
                                  {text}
                                </button>
                              ) : (
                                text
                              )}
                            </td>
                          );
                        })}
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            )}
          </article>
        )}
      </div>
    </div>
  );
}
