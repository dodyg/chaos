const scenes = import.meta.glob("../../Chaos.Desktop/frontend/src/assets/day-backgrounds/*.svg", {
  eager: true,
  query: "?url&no-inline",
  import: "default",
});

import { sceneNames } from "./backgroundChoice.js";

/** The scenes this build has, with the URL of each SVG. */
export const sceneOptions = sceneNames.flatMap(([id, name]) => {
  const url = scenes[`../../Chaos.Desktop/frontend/src/assets/day-backgrounds/${id}.svg`];
  return url ? [{ id, name, url }] : [];
});

/** The style for a device choice ("none" or a scene id), or the account's My Day background when the device has not chosen. */
export function personalBackgroundStyle(choice, accountBackground) {
  if (choice === "none") return undefined;
  return choice ? sceneBackgroundStyle(choice) : dayBackgroundStyle(accountBackground);
}

export function sceneBackgroundStyle(name) {
  if (typeof name !== "string" || !/^[a-z]+$/i.test(name)) return undefined;
  const url = scenes[`../../Chaos.Desktop/frontend/src/assets/day-backgrounds/${name.toLowerCase()}.svg`];
  return url ? { backgroundImage: `url("${url}")` } : undefined;
}

export function dayBackgroundStyle(raw) {
  try {
    const background = JSON.parse(raw);
    if (background?.kind === "color" && /^#[0-9a-f]{6}$/i.test(background.value)) return { backgroundColor: background.value };
    if (background?.kind === "scene" && /^[a-z]+$/.test(background.value)) {
      return sceneBackgroundStyle(background.value);
    }
  } catch {
    return undefined;
  }
  return undefined;
}
