import { useEffect, useId, useRef, useState } from "react";
import { PRODUCT_VERSION } from "../../app/product";
import { Logo } from "../../ui/Logo";
import { openFeedbackForm } from "../../lib/links";
import type { HelpTarget } from "./content";
import { searchHelp } from "./model";
import "./help.css";

/** 使用說明與常見問題 — offline, opened from the menu, the top bar or F1. */
export function HelpPage({ onGo, version }: { onGo(target: HelpTarget): void; version?: string }) {
  const [query, setQuery] = useState("");
  const search = useRef<HTMLInputElement>(null);
  const id = useId();
  useEffect(() => search.current?.focus(), []);
  const { guide, faq } = searchHelp(query);
  const searching = query.trim() !== "";

  return (
    <div className="help-page">
      <div className="help-head">
        <Logo size={40} />
        <div>
          <h1 className="shell-title">使用說明與常見問題</h1>
          <p className="shell-empty">版本 {version ?? PRODUCT_VERSION}　·　隨時按 F1 回到這一頁</p>
        </div>
        <button type="button" className="btn btn-secondary help-feedback" onClick={() => void openFeedbackForm().catch(() => undefined)}>
          回報問題或意見
        </button>
      </div>

      <div className="field help-search">
        <label className="field-label" htmlFor={`${id}-q`}>搜尋說明</label>
        <input
          id={`${id}-q`}
          ref={search}
          className="input"
          type="search"
          value={query}
          placeholder="例如：20 筆、Ctrl+B、關帳、扣繳"
          onChange={(e) => setQuery(e.target.value)}
        />
        <span className="field-hint" role="status">
          {searching ? `找到 ${guide.length} 個步驟、${faq.length} 個問題` : `${guide.length} 個步驟、${faq.length} 個常見問題`}
        </span>
      </div>

      {guide.length > 0 && (
        <section aria-labelledby={`${id}-guide`}>
          <h2 id={`${id}-guide`} className="help-h2">使用說明</h2>
          <ol className="help-steps">
            {guide.map((s) => (
              <li key={s.title} className="help-step card">
                <h3>{s.title}</h3>
                <p>{s.body}</p>
                {s.go && (
                  <button type="button" className="btn btn-secondary" onClick={() => onGo(s.go!.target)}>
                    {s.go.label}
                  </button>
                )}
              </li>
            ))}
          </ol>
        </section>
      )}

      {faq.length > 0 && (
        <section aria-labelledby={`${id}-faq`}>
          <h2 id={`${id}-faq`} className="help-h2">常見問題</h2>
          <div className="help-faq">
            {faq.map((f) => (
              <details key={f.q} open={searching}>
                <summary>{f.q}</summary>
                <p>{f.a}</p>
              </details>
            ))}
          </div>
        </section>
      )}

      {searching && guide.length === 0 && faq.length === 0 && (
        <p className="shell-empty">找不到「{query.trim()}」的說明，試試較短的關鍵字，例如「備份」「報表」。</p>
      )}
    </div>
  );
}
