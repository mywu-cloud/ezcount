import type { TrialStatus } from "../api/trial";
import "./TrialIndicator.css";

interface Props {
  status: TrialStatus | null;
  onUpgrade?: () => void;
}

/**
 * Status-bar item 「試用版　已用 N／20 筆　升級」 (01-product-and-trial.md 試用版的介面提示):
 * normal at 0–15 used, warning colours at 16–19, full at 20. Hidden for licensed editions.
 */
export function TrialIndicator({ status, onUpgrade }: Props) {
  if (!status || status.edition !== "trial" || status.limit === null) return null;
  const state = status.full ? "full" : status.warning ? "warning" : "normal";

  return (
    <span className="trial-indicator" data-state={state}>
      <span>
        試用版　已用 {status.used}／{status.limit} 筆
        {status.full && "（已達上限）"}
      </span>
      <button type="button" className="trial-upgrade" onClick={onUpgrade}>
        升級
      </button>
    </span>
  );
}

/** Light notice after each new record while 16–19 are used: 「還可以新增 X 筆」. */
export function trialToast(status: TrialStatus): string | null {
  return status.warning && status.remaining !== null ? `還可以新增 ${status.remaining} 筆` : null;
}
