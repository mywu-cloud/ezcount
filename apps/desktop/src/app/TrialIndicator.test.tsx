import { fireEvent, render, screen } from "@testing-library/react";
import type { TrialStatus } from "../api/trial";
import { TrialIndicator, trialToast } from "./TrialIndicator";

const status = (used: number, edition: TrialStatus["edition"] = "trial"): TrialStatus => {
  const limit = edition === "trial" ? 20 : null;
  const remaining = limit === null ? null : Math.max(0, limit - used);
  return {
    edition,
    used,
    limit,
    remaining,
    warning: remaining !== null && remaining > 0 && remaining <= 4,
    full: remaining === 0,
  };
};

describe("TrialIndicator", () => {
  it("shows usage in the normal state up to 15", () => {
    const { container } = render(<TrialIndicator status={status(12)} />);
    expect(screen.getByText(/試用版\s已用 12／20 筆/)).toBeInTheDocument();
    expect(container.querySelector(".trial-indicator")).toHaveAttribute("data-state", "normal");
  });

  it("switches to the warning state at 16–19", () => {
    const { container } = render(<TrialIndicator status={status(16)} />);
    expect(container.querySelector(".trial-indicator")).toHaveAttribute("data-state", "warning");
    expect(trialToast(status(16))).toBe("還可以新增 4 筆");
    expect(trialToast(status(15))).toBeNull();
  });

  it("marks the limit and offers the upgrade", () => {
    const onUpgrade = vi.fn();
    const { container } = render(<TrialIndicator status={status(20)} onUpgrade={onUpgrade} />);
    expect(screen.getByText(/已達上限/)).toBeInTheDocument();
    expect(container.querySelector(".trial-indicator")).toHaveAttribute("data-state", "full");
    fireEvent.click(screen.getByRole("button", { name: "升級" }));
    expect(onUpgrade).toHaveBeenCalledOnce();
    expect(trialToast(status(20))).toBeNull();
  });

  it("is hidden for licensed editions and before the status is known", () => {
    const { container, rerender } = render(<TrialIndicator status={status(57, "business")} />);
    expect(container).toBeEmptyDOMElement();
    rerender(<TrialIndicator status={null} />);
    expect(container).toBeEmptyDOMElement();
  });
});
