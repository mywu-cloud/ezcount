import { useId, useMemo, useState, type KeyboardEvent } from "react";
import type { Account } from "../../api/types";

const MAX_OPTIONS = 50;

export const accountLabel = (a: Account) => `${a.code} ${a.name}`;

/** Code prefix first, then names containing the text. */
export function matchAccounts(accounts: Account[], query: string): Account[] {
  const q = query.trim().toLowerCase();
  if (!q) return accounts.slice(0, MAX_OPTIONS);
  const byCode = accounts.filter((a) => a.code.startsWith(q));
  const byName = accounts.filter(
    (a) =>
      !a.code.startsWith(q) &&
      (a.name.toLowerCase().includes(q) ||
        accountLabel(a).toLowerCase().includes(q)),
  );
  return [...byCode, ...byName].slice(0, MAX_OPTIONS);
}

interface Props {
  accounts: Account[];
  value: string;
  onChange(accountId: string): void;
  /** Enter confirmed a choice: the editor moves to the next field. */
  onCommit(): void;
  label: string;
  disabled?: boolean;
  invalid?: boolean;
  navId?: string;
}

/**
 * 科目自動完成 (05-ui-spec.md): type a code or part of a name, ↑↓ to choose, Enter to confirm,
 * Esc to cancel. WAI-ARIA combobox with a listbox popup.
 */
export function AccountCombobox({
  accounts,
  value,
  onChange,
  onCommit,
  label,
  disabled,
  invalid,
  navId,
}: Props) {
  const listId = useId();
  const selected = accounts.find((a) => a.id === value);
  const [query, setQuery] = useState<string | null>(null);
  const [active, setActive] = useState(0);
  const open = query !== null;
  const options = useMemo(
    () => (open ? matchAccounts(accounts, query) : []),
    [accounts, open, query],
  );

  const choose = (a: Account | undefined) => {
    if (a) onChange(a.id);
    setQuery(null);
  };

  const onKeyDown = (e: KeyboardEvent<HTMLInputElement>) => {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      if (!open) {
        setQuery("");
        setActive(0);
        return;
      }
      const delta = e.key === "ArrowDown" ? 1 : -1;
      setActive((i) =>
        Math.min(Math.max(i + delta, 0), Math.max(options.length - 1, 0)),
      );
    } else if (e.key === "Enter" && !e.ctrlKey && !e.metaKey) {
      if (open) {
        e.preventDefault();
        e.stopPropagation();
        const pick = options[active];
        if (pick || selected) {
          choose(pick);
          onCommit();
        }
      }
      // Closed: the editor's Enter handling moves on.
    } else if (e.key === "Escape" && open) {
      e.preventDefault();
      e.stopPropagation();
      setQuery(null);
    }
  };

  const onBlur = () => {
    if (!open) return;
    // An exact code typed without choosing from the list still counts.
    const exact = accounts.find((a) => a.code === query.trim());
    choose(exact);
  };

  return (
    <div className="combobox">
      <input
        className="input"
        role="combobox"
        aria-label={label}
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-invalid={invalid}
        aria-activedescendant={
          open && options[active]
            ? `${listId}-${options[active].id}`
            : undefined
        }
        data-nav={navId}
        autoComplete="off"
        disabled={disabled}
        value={open ? query : selected ? accountLabel(selected) : ""}
        placeholder="科目代號或名稱"
        onChange={(e) => {
          // Typing after a chosen account (e.g. after F3 copied one in) starts a new search
          // rather than appending to "代號 名稱".
          const shown = selected ? accountLabel(selected) : "";
          const text = e.target.value;
          setQuery(!open && shown && text.startsWith(shown) ? text.slice(shown.length) : text);
          setActive(0);
        }}
        onKeyDown={onKeyDown}
        onBlur={onBlur}
        // Typing replaces the shown "代號 名稱" instead of appending to it.
        onFocus={(e) => e.target.select()}
      />
      {open && (
        <ul
          className="combobox-list"
          id={listId}
          role="listbox"
          aria-label={`${label}選項`}
        >
          {options.length === 0 ? (
            <li className="combobox-empty">找不到符合的明細科目</li>
          ) : (
            options.map((a, i) => (
              <li
                key={a.id}
                id={`${listId}-${a.id}`}
                role="option"
                aria-selected={i === active}
                className="combobox-option"
                // Mouse down instead of click so the input's blur does not close the list first.
                onMouseDown={(e) => {
                  e.preventDefault();
                  choose(a);
                }}
              >
                <span className="combobox-code">{a.code}</span> {a.name}
              </li>
            ))
          )}
        </ul>
      )}
    </div>
  );
}
