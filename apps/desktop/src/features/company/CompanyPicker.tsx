import type { Company } from "../../api/types";
import "../auth/auth.css";

export function CompanyPicker({ companies, onPick }: { companies: Company[]; onPick(company: Company): void }) {
  return (
    <main className="auth-page">
      <div className="auth-card card">
        <h1 className="auth-title">選擇公司</h1>
        {companies.map((c) => (
          <button key={c.id} type="button" className="btn btn-secondary" onClick={() => onPick(c)}>
            {c.shortName}
            {c.taxId && `（${c.taxId}）`}
          </button>
        ))}
      </div>
    </main>
  );
}
