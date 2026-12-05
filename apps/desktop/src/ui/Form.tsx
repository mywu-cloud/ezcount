import { useId, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes } from "react";
import "./ui.css";

interface FieldProps {
  label: string;
  error?: string | null;
  hint?: ReactNode;
  required?: boolean;
  children: (props: { id: string; "aria-invalid": boolean; "aria-describedby"?: string }) => ReactNode;
}

/** Label on top, 2px danger border and the message below on error (05-ui-spec.md 輸入框). */
export function Field({ label, error, hint, required, children }: FieldProps) {
  const id = useId();
  const describedBy = error ? `${id}-error` : hint ? `${id}-hint` : undefined;
  return (
    <div className="field" data-invalid={error ? "true" : undefined}>
      <label className="field-label" htmlFor={id}>
        {label}
        {required && <span className="field-required">（必填）</span>}
      </label>
      {children({ id, "aria-invalid": !!error, "aria-describedby": describedBy })}
      {error ? (
        <p className="field-error" id={`${id}-error`} role="alert">
          {error}
        </p>
      ) : hint ? (
        <p className="field-hint" id={`${id}-hint`}>
          {hint}
        </p>
      ) : null}
    </div>
  );
}

type TextFieldProps = Omit<InputHTMLAttributes<HTMLInputElement>, "onChange" | "value"> & {
  label: string;
  value: string;
  onValueChange(value: string): void;
  error?: string | null;
  hint?: ReactNode;
};

export function TextField({ label, value, onValueChange, error, hint, required, ...rest }: TextFieldProps) {
  return (
    <Field label={label} error={error} hint={hint} required={required}>
      {(a) => (
        <input className="input" {...rest} {...a} required={required} value={value} onChange={(e) => onValueChange(e.target.value)} />
      )}
    </Field>
  );
}

type SelectFieldProps = Omit<SelectHTMLAttributes<HTMLSelectElement>, "onChange" | "value"> & {
  label: string;
  value: string;
  onValueChange(value: string): void;
  options: { value: string; label: string }[];
  error?: string | null;
  hint?: ReactNode;
};

export function SelectField({ label, value, onValueChange, options, error, hint, required, ...rest }: SelectFieldProps) {
  return (
    <Field label={label} error={error} hint={hint} required={required}>
      {(a) => (
        <select className="input" {...rest} {...a} value={value} onChange={(e) => onValueChange(e.target.value)}>
          {options.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
      )}
    </Field>
  );
}

export function Notice({ tone = "info", children }: { tone?: "info" | "warning" | "danger" | "success"; children: ReactNode }) {
  return (
    <div className="notice" data-tone={tone} role={tone === "danger" ? "alert" : "status"}>
      {children}
    </div>
  );
}
