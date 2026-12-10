import { useEffect, useState } from "react";
import { Check, Monitor, Moon, Palette, Sun } from "lucide-react";
import { Button } from "@/components/ui/button";
import { effectiveScheme, presetThemes, themeColor } from "../../Chaos.Desktop/frontend/src/appearance";

const storageKey = "chaos.pwa.theme.v1";

/** The preset this device chose, or null to follow the account theme. Unknown or unreadable values mean "follow the account". */
export function readThemeChoice(storage) {
  try {
    const name = storage?.getItem(storageKey);
    return presetThemes.some((theme) => theme.name === name) ? name : null;
  } catch {
    return null;
  }
}

const modeKey = "chaos.pwa.mode.v1";

/** "light" or "dark" when this device forces one; null leaves each theme to its own mode (usually the device setting). */
export function readModeChoice(storage) {
  try {
    const mode = storage?.getItem(modeKey);
    return mode === "light" || mode === "dark" ? mode : null;
  } catch {
    return null;
  }
}

/** The theme to show: this device's preset when one is chosen, otherwise the account's, in the forced mode if there is one. */
export function pickTheme(choice, accountTheme, mode = null) {
  const theme = presetThemes.find((preset) => preset.name === choice) ?? accountTheme;
  return mode ? { ...theme, mode } : theme;
}

/** Kept on this device only; the account theme set on the desktop is not changed. */
export function useThemeChoice() {
  const [choice, setChoice] = useState(() => readThemeChoice(globalThis.localStorage));
  useEffect(() => {
    try {
      if (choice) globalThis.localStorage?.setItem(storageKey, choice);
      else globalThis.localStorage?.removeItem(storageKey);
    } catch {
      // Storage can be full or blocked; the choice then lasts until the page is closed.
    }
  }, [choice]);
  return [choice, setChoice];
}

export function useModeChoice() {
  const [mode, setMode] = useState(() => readModeChoice(globalThis.localStorage));
  useEffect(() => {
    try {
      if (mode) globalThis.localStorage?.setItem(modeKey, mode);
      else globalThis.localStorage?.removeItem(modeKey);
    } catch {
      // Storage can be full or blocked; the choice then lasts until the page is closed.
    }
  }, [mode]);
  return [mode, setMode];
}

const modes = [
  { value: null, label: "Auto", Icon: Monitor },
  { value: "light", label: "Light", Icon: Sun },
  { value: "dark", label: "Dark", Icon: Moon },
];

function Swatch({ theme, mode }) {
  // Show the colours the theme really has here, so "system" follows the device like the page does.
  const scheme = effectiveScheme(mode ? { mode } : theme);
  return (
    <span className="theme-swatch" aria-hidden="true" style={{ background: themeColor(theme, scheme, "background") }}>
      <i style={{ background: themeColor(theme, scheme, "surface") }} />
      <i style={{ background: theme.accent }} />
    </span>
  );
}

export function ThemePicker({ choice, onChoose, mode, onMode }) {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    if (!open) return undefined;
    const close = (event) => event.key === "Escape" && setOpen(false);
    addEventListener("keydown", close);
    return () => removeEventListener("keydown", close);
  }, [open]);
  const pick = (name) => {
    onChoose(name);
    setOpen(false);
  };
  return (
    <div className="theme-picker">
      <Button
        variant="ghost"
        size="icon"
        className="icon-button"
        onClick={() => setOpen((value) => !value)}
        aria-label="Theme"
        aria-expanded={open}
        title="Theme"
      >
        <Palette />
      </Button>
      {open && (
        <>
          <div className="theme-scrim" onClick={() => setOpen(false)} aria-hidden="true" />
          <div className="theme-menu" role="menu" aria-label="Choose a theme">
            <div className="theme-modes" role="group" aria-label="Light or dark">
              {modes.map(({ value, label, Icon }) => (
                <button key={label} type="button" aria-pressed={mode === value} onClick={() => onMode(value)}>
                  <Icon size={16} />
                  {label}
                </button>
              ))}
            </div>
            <button type="button" role="menuitemradio" aria-checked={choice === null} onClick={() => pick(null)}>
              <span className="theme-swatch theme-swatch-account" aria-hidden="true" />
              <span>Account theme</span>
              {choice === null && <Check size={16} />}
            </button>
            {presetThemes.map((theme) => (
              <button
                key={theme.name}
                type="button"
                role="menuitemradio"
                aria-checked={choice === theme.name}
                onClick={() => pick(theme.name)}
              >
                <Swatch theme={theme} mode={mode} />
                <span>{theme.name}</span>
                {choice === theme.name && <Check size={16} />}
              </button>
            ))}
          </div>
        </>
      )}
    </div>
  );
}
