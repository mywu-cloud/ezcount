import { invoke, isTauri } from "@tauri-apps/api/core";

/** Google 表單：問題回報、意見回饋與詢問. The desktop app opens it via the fixed Rust command. */
export const FEEDBACK_FORM_URL =
  "https://docs.google.com/forms/d/e/1FAIpQLSd8YC5sOm7AWvikAImnzg4hoWjhX6GI80rgCvMMZJ3CzCuNJg/viewform";

/** Opens the form in the default browser (desktop) or a new tab (browser development). */
export async function openFeedbackForm(): Promise<void> {
  if (isTauri()) await invoke("open_feedback_form");
  else window.open(FEEDBACK_FORM_URL, "_blank", "noopener");
}
