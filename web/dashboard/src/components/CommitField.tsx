import { Autocomplete, TextInput } from "@mantine/core";
import { useState } from "react";

export interface CommitFieldProps {
  label: string;
  description?: string;
  placeholder?: string;
  value: string;
  /** Suggestions; with them, the field is an autocomplete. */
  data?: string[];
  disabled?: boolean;
  onCommit: (value: string) => void;
}

/**
 * A text field for editors that rewrite a file on each change: it commits when it loses focus, Enter is pressed, or a
 * suggestion is picked, not on every keystroke. Give it a `key` that changes with `value`, so an edit made elsewhere
 * (e.g. in the YAML) replaces what it shows.
 */
export function CommitField({ label, description, placeholder, value, data, disabled, onCommit }: CommitFieldProps) {
  const [draft, setDraft] = useState(value);
  const commit = () => draft.trim() !== value && onCommit(draft.trim());
  const shared = {
    label,
    description,
    placeholder,
    value: draft,
    disabled,
    onBlur: commit,
    onKeyDown: (e: React.KeyboardEvent) => e.key === "Enter" && commit(),
  };
  return data ? (
    <Autocomplete {...shared} data={data} onChange={setDraft} onOptionSubmit={(v) => v !== value && onCommit(v)} />
  ) : (
    <TextInput {...shared} onChange={(e) => setDraft(e.currentTarget.value)} />
  );
}
