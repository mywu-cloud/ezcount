/**
 * Hands a downloaded file to the browser or WebView to save. In the desktop app the WebView's own
 * download handling saves it (see docs/00-decisions.md, B8).
 */
export function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = fileName;
  // Chromium only honours the file name for a link that is in the document.
  a.style.display = "none";
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}
