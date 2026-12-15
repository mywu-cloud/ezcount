import mark from "../assets/logo-mark.svg";
import { PRODUCT_NAME } from "../app/product";

/**
 * 小帳房「算盤」標誌 (logo direction B, chosen 2026-12-15): the mark is a fixed brand artwork
 * (src/assets/logo-mark.svg, also the source of the app icons); the wordmark uses the design tokens.
 */
export function Logo({ size = 32, wordmark = true }: { size?: number; wordmark?: boolean }) {
  return (
    <span className="logo">
      <img className="logo-mark" src={mark} width={size} height={size} alt={wordmark ? "" : PRODUCT_NAME} />
      {wordmark && <span className="logo-word">{PRODUCT_NAME}</span>}
    </span>
  );
}
