import React, { useEffect, useState } from "react";
import { Check, ImageIcon } from "lucide-react";
import { Button } from "@/components/ui/button";

/**
 * Chooses the My Day and Feeds background on this device from the desktop's standard scenes. "Account background" follows what
 * the desktop set; "None" turns the picture off. Pages keep the background written in their own properties.
 */
export function BackgroundPicker({ scenes, choice, onChoose }) {
  const [open, setOpen] = useState(false);
  useEffect(() => {
    if (!open) return undefined;
    const close = (event) => event.key === "Escape" && setOpen(false);
    globalThis.addEventListener?.("keydown", close);
    return () => globalThis.removeEventListener?.("keydown", close);
  }, [open]);
  const pick = (value) => {
    onChoose(value);
    setOpen(false);
  };
  return (
    <div className="theme-picker">
      <Button
        variant="ghost"
        size="icon"
        className="icon-button"
        onClick={() => setOpen((value) => !value)}
        aria-label="Background"
        aria-expanded={open}
        title="Background"
      >
        <ImageIcon />
      </Button>
      {open && (
        <>
          <div className="theme-scrim" onClick={() => setOpen(false)} aria-hidden="true" />
          <div className="theme-menu background-menu" role="menu" aria-label="Choose a background">
            <div className="background-grid">
              <button type="button" role="menuitemradio" aria-checked={choice === null} onClick={() => pick(null)}>
                <span className="background-tile background-tile-text">Account background</span>
                {choice === null && <Check size={16} />}
              </button>
              <button type="button" role="menuitemradio" aria-checked={choice === "none"} onClick={() => pick("none")}>
                <span className="background-tile background-tile-text">None</span>
                {choice === "none" && <Check size={16} />}
              </button>
              {scenes.map((scene) => (
                <button key={scene.id} type="button" role="menuitemradio" aria-checked={choice === scene.id} onClick={() => pick(scene.id)}>
                  <img className="background-tile" src={scene.url} alt="" loading="lazy" />
                  <span>{scene.name}</span>
                  {choice === scene.id && <Check size={16} />}
                </button>
              ))}
            </div>
          </div>
        </>
      )}
    </div>
  );
}
