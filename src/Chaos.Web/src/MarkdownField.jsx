import React, { useLayoutEffect, useRef, useState } from "react";
import {
  Bold,
  Code,
  Ellipsis,
  Eye,
  Heading2,
  Italic,
  Link,
  List,
  ListChecks,
  ListOrdered,
  PenLine,
  Quote,
  Smile,
  SquareCode,
  Strikethrough,
  Table,
} from "lucide-react";
import { Button } from "@/components/ui/button";
import { markdownAlerts } from "../../Chaos.Desktop/frontend/src/markdownAlerts";
import { alertEdit, formatEdit } from "../../Chaos.Desktop/frontend/src/markdownEditing";
import { commonEmoji, emojiQueryAt, searchEmoji } from "../../Chaos.Desktop/frontend/src/markdownEmoji";
import { continueList } from "../../Chaos.Desktop/frontend/src/outline";
import { MarkdownNotes, markdownAlertIcons } from "./MarkdownNotes.jsx";

export function MarkdownField({ id, label, value, onChange, disabled, maxLength, rows, required }) {
  const area = useRef(null);
  const selection = useRef(null);
  const [preview, setPreview] = useState(false);
  const [picker, setPicker] = useState(false);
  const [more, setMore] = useState(false);
  const [search, setSearch] = useState("");
  const [completion, setCompletion] = useState(null);
  const [active, setActive] = useState(0);
  const options = completion ? searchEmoji(completion.query, 6) : [];
  const pickerQuery = search.trim().replace(/^:|:$/g, "").toLowerCase();
  const emoji = pickerQuery ? searchEmoji(pickerQuery, 24) : commonEmoji;
  const listId = `${id}-emoji-options`;
  const showOptions = !disabled && !picker && options.length > 0;

  useLayoutEffect(() => {
    if (selection.current && area.current) {
      area.current.setSelectionRange(...selection.current);
      selection.current = null;
    }
  }, [value, preview]);

  function apply({ start, end, insert, selectionStart, selectionEnd }) {
    const next = value.slice(0, start) + insert + value.slice(end);
    if (disabled || (maxLength !== undefined && next.length > maxLength)) return;
    const element = area.current;
    setCompletion(null);
    element.focus();
    element.setSelectionRange(start, end);
    let native = false;
    try {
      native = typeof document.execCommand === "function" && document.execCommand("insertText", false, insert);
    } catch {
      native = false;
    }
    if (native && element.value === next) {
      element.setSelectionRange(selectionStart, selectionEnd);
      setCompletion(null);
    } else if (next === value) {
      element.setSelectionRange(selectionStart, selectionEnd);
    } else {
      selection.current = [selectionStart, selectionEnd];
      onChange(next);
    }
  }

  function insertEmoji(symbol, replaceShortcode = false) {
    const { selectionStart, selectionEnd } = area.current;
    const start = replaceShortcode ? completion.start : selectionStart;
    const caret = start + symbol.length;
    setPicker(false);
    apply({ start, end: selectionEnd, insert: symbol, selectionStart: caret, selectionEnd: caret });
  }

  function trackCompletion(element) {
    const next = element.selectionStart === element.selectionEnd ? emojiQueryAt(element.value, element.selectionStart) : null;
    if (next?.start === completion?.start && next?.query === completion?.query) return;
    setCompletion(next);
    setActive(0);
  }

  function handleKeyDown(event) {
    if (event.nativeEvent.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return;
    if (showOptions) {
      if (event.key === "ArrowDown" || event.key === "ArrowUp") {
        event.preventDefault();
        setActive((current) => (current + (event.key === "ArrowDown" ? 1 : options.length - 1)) % options.length);
        return;
      }
      if (event.key === "Enter") {
        event.preventDefault();
        insertEmoji(options[active].emoji, true);
        return;
      }
      if (event.key === "Escape") {
        event.preventDefault();
        setCompletion(null);
        return;
      }
    }
    if (event.key === "Enter") {
      const { selectionStart, selectionEnd } = event.currentTarget;
      const edit = continueList(value, selectionStart, selectionEnd);
      if (edit && (maxLength === undefined || value.length + edit.insert.length - (edit.end - edit.start) <= maxLength)) {
        event.preventDefault();
        apply(edit);
      }
    }
  }

  function showPreview(next) {
    setPicker(false);
    setCompletion(null);
    setPreview(next);
  }

  function tool(title, Icon, action, color) {
    return (
      <Button
        key={title}
        type="button"
        variant="ghost"
        size="icon-sm"
        className={color}
        aria-label={title}
        title={title}
        disabled={disabled}
        onMouseDown={(event) => event.preventDefault()}
        onClick={() => action(area.current.selectionStart, area.current.selectionEnd)}
      >
        <Icon aria-hidden="true" />
      </Button>
    );
  }

  return (
    <div
      className="markdown-field"
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) {
          setCompletion(null);
          setPicker(false);
        }
      }}
    >
      <div className="markdown-field-modes" role="group" aria-label={`${label} view`}>
        <Button
          type="button"
          variant={preview ? "ghost" : "secondary"}
          size="sm"
          aria-pressed={!preview}
          onClick={() => showPreview(false)}
        >
          <PenLine aria-hidden="true" />
          Write
        </Button>
        <Button type="button" variant={preview ? "secondary" : "ghost"} size="sm" aria-pressed={preview} onClick={() => showPreview(true)}>
          <Eye aria-hidden="true" />
          Preview
        </Button>
      </div>
      {preview ? (
        <div className="markdown-field-preview" aria-label={`${label} preview`} role="region">
          {value.trim() ? (
            <MarkdownNotes onChecklistChange={disabled ? undefined : onChange}>{value}</MarkdownNotes>
          ) : (
            <p>Nothing written yet.</p>
          )}
        </div>
      ) : (
        <>
          <div role="toolbar" aria-label={`${label} formatting`} className="markdown-field-tools">
            {tool("Bold", Bold, (start, end) => apply(formatEdit(value, start, end, "bold")))}
            {tool("Italic", Italic, (start, end) => apply(formatEdit(value, start, end, "italic")))}
            {tool("Heading", Heading2, (start, end) => apply(formatEdit(value, start, end, "heading")))}
            {tool("Bullet list", List, (start, end) => apply(formatEdit(value, start, end, "bullets")))}
            {tool("Link", Link, (start, end) => apply(formatEdit(value, start, end, "link")))}
            {tool("Checklist", ListChecks, (start, end) => apply(formatEdit(value, start, end, "checklist")))}
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              aria-label="Insert emoji"
              aria-expanded={picker}
              title="Insert emoji"
              disabled={disabled}
              onClick={() => {
                setCompletion(null);
                setSearch("");
                setPicker(!picker);
              }}
            >
              <Smile aria-hidden="true" />
            </Button>
            <Button
              type="button"
              variant={more ? "secondary" : "ghost"}
              size="icon-sm"
              aria-label="More formatting"
              aria-expanded={more}
              title="More formatting"
              disabled={disabled}
              onClick={() => setMore(!more)}
            >
              <Ellipsis aria-hidden="true" />
            </Button>
            {more && (
              <div role="group" aria-label="More formatting options" className="markdown-field-more">
                {tool("Strikethrough", Strikethrough, (start, end) => apply(formatEdit(value, start, end, "strike")))}
                {tool("Numbered list", ListOrdered, (start, end) => apply(formatEdit(value, start, end, "numbers")))}
                {tool("Quote", Quote, (start, end) => apply(formatEdit(value, start, end, "quote")))}
                {tool("Code", Code, (start, end) => apply(formatEdit(value, start, end, "code")))}
                {tool("Code block", SquareCode, (start, end) => apply(formatEdit(value, start, end, "codeBlock")))}
                {tool("Table", Table, (start, end) => apply(formatEdit(value, start, end, "table")))}
                <div role="group" aria-label="Markdown alerts" className="markdown-field-alerts">
                  {Object.entries(markdownAlerts).map(([type, { title, color }]) =>
                    tool(
                      `Insert ${title} alert`,
                      markdownAlertIcons[type],
                      (start, end) => apply(alertEdit(value, start, end, type)),
                      color,
                    ),
                  )}
                </div>
              </div>
            )}
          </div>
          {picker && (
            <div
              className="markdown-emoji-picker"
              role="group"
              aria-label="Emoji picker"
              onKeyDown={(event) => {
                if (event.key === "Escape") {
                  event.preventDefault();
                  setPicker(false);
                  area.current.focus();
                }
              }}
            >
              <input
                type="search"
                aria-label="Search emoji"
                placeholder="Search emoji"
                value={search}
                onChange={(event) => setSearch(event.target.value)}
              />
              <div className="markdown-emoji-grid">
                {emoji.map(({ emoji: symbol, name, description }) => (
                  <Button
                    key={symbol}
                    type="button"
                    variant="ghost"
                    size="icon-sm"
                    aria-label={description}
                    title={`:${name}:`}
                    onClick={() => insertEmoji(symbol)}
                  >
                    {symbol}
                  </Button>
                ))}
              </div>
              {emoji.length === 0 && <p role="status">No emoji found.</p>}
            </div>
          )}
          <textarea
            ref={area}
            id={id}
            aria-label={label}
            rows={rows}
            value={value}
            disabled={disabled}
            maxLength={maxLength}
            required={required}
            role={showOptions ? "combobox" : undefined}
            aria-autocomplete={showOptions ? "list" : undefined}
            aria-expanded={showOptions || undefined}
            aria-controls={showOptions ? listId : undefined}
            aria-activedescendant={showOptions ? `${listId}-${active}` : undefined}
            onChange={(event) => {
              onChange(event.target.value);
              trackCompletion(event.target);
            }}
            onSelect={(event) => trackCompletion(event.currentTarget)}
            onKeyDown={handleKeyDown}
          />
          {showOptions && (
            <div id={listId} role="listbox" aria-label="Emoji suggestions" className="markdown-emoji-options">
              {options.map(({ emoji: symbol, name }, index) => (
                <button
                  key={symbol}
                  type="button"
                  role="option"
                  id={`${listId}-${index}`}
                  aria-selected={active === index}
                  tabIndex={-1}
                  onPointerDown={(event) => event.preventDefault()}
                  onClick={() => insertEmoji(symbol, true)}
                >
                  <span aria-hidden="true">{symbol}</span> :{name}:
                </button>
              ))}
            </div>
          )}
        </>
      )}
    </div>
  );
}
