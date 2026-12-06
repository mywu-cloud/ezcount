/** 附件 (B10): the same rules as the API's AttachmentRules, so the app can warn before uploading. */
export const ACCEPT = "image/jpeg,image/png,image/webp,image/heic,application/pdf";
export const MAX_FILE_BYTES = 10 * 1024 * 1024;
export const MAX_PER_RECORD = 5;

export type PreviewKind = "image" | "pdf" | "none";

/** HEIC is accepted for storage but most WebViews cannot show it, so it is downloaded instead. */
export function previewKind(mime: string): PreviewKind {
  if (mime === "application/pdf") return "pdf";
  if (mime === "image/jpeg" || mime === "image/png" || mime === "image/webp") return "image";
  return "none";
}

export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`;
}

/** A problem with a file before uploading, or null. */
export function checkFile(file: { name: string; size: number; type: string }): string | null {
  if (file.size > MAX_FILE_BYTES) return `「${file.name}」超過 10 MB，請縮小照片後再上傳。`;
  if (file.type && !ACCEPT.split(",").includes(file.type)) return `「${file.name}」不是 JPEG、PNG、WebP、HEIC 圖片或 PDF 檔。`;
  return null;
}
