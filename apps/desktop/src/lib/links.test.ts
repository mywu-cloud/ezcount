import rust from "../../src-tauri/src/links.rs?raw";
import { describe, expect, it, vi } from "vitest";

const invoke = vi.fn();
vi.mock("@tauri-apps/api/core", () => ({ invoke: (...a: unknown[]) => invoke(...a), isTauri: () => true }));

describe("feedback form", () => {
  it("asks the desktop shell to open the fixed form, never passing a URL", async () => {
    const { openFeedbackForm, FEEDBACK_FORM_URL } = await import("./links");
    await openFeedbackForm();
    expect(invoke).toHaveBeenCalledWith("open_feedback_form");
    // The Rust command opens its own copy of the address: keep the two the same.
    expect(rust).toContain(FEEDBACK_FORM_URL);
    expect(FEEDBACK_FORM_URL).toMatch(/^https:\/\/docs\.google\.com\/forms\/d\/e\/[\w-]+\/viewform$/);
  });
});
