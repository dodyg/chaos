import { useEffect, useState } from "react";
import { Check, Palette } from "lucide-react";
import { Button } from "@/components/ui/button";
import { presetThemes, themeColor } from "../../Chaos.Desktop/frontend/src/appearance";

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

/** The theme to show: this device's preset when one is chosen, otherwise the account's. */
export function pickTheme(choice, accountTheme) {
  return presetThemes.find((theme) => theme.name === choice) ?? accountTheme;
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

function Swatch({ theme }) {
  const scheme = theme.mode === "dark" ? "dark" : "light";
  return (
    <span className="theme-swatch" aria-hidden="true" style={{ background: themeColor(theme, scheme, "background") }}>
      <i style={{ background: themeColor(theme, scheme, "surface") }} />
      <i style={{ background: theme.accent }} />
    </span>
  );
}

export function ThemePicker({ choice, onChoose }) {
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
                <Swatch theme={theme} />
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
