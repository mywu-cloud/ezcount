import { FAQ, GUIDE, type FaqItem, type GuideStep } from "./content";

/** Lower-case, full-width letters and digits to half-width, no spaces: 「Ｆ１」「f 1」 both find "F1". */
export function normalize(s: string): string {
  return s
    .normalize("NFKC")
    .toLowerCase()
    .replace(/\s+/g, "");
}

/** Every word of the query must appear in the title or text (words split on spaces). */
export function matches(query: string, ...texts: string[]): boolean {
  const words = query.split(/\s+/).map(normalize).filter(Boolean);
  if (words.length === 0) return true;
  const hay = normalize(texts.join(" "));
  return words.every((w) => hay.includes(w));
}

export function searchHelp(query: string, guide: GuideStep[] = GUIDE, faq: FaqItem[] = FAQ) {
  return {
    guide: guide.filter((s) => matches(query, s.title, s.body)),
    faq: faq.filter((f) => matches(query, f.q, f.a)),
  };
}
