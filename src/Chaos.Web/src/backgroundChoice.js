const storageKey = "chaos.pwa.background.v1";

/** The standard scenes of the desktop's My Day background chooser, in its order (id = the SVG's file name). */
export const sceneNames = [
  ["sunset", "Mountain sunset"],
  ["tide", "Ocean tide"],
  ["botanical", "Botanical"],
  ["constellation", "Night sky"],
  ["dunes", "Desert dunes"],
  ["orbit", "Orbit"],
  ["aurora", "Northern lights"],
  ["pines", "Misty pines"],
  ["hills", "Rolling hills"],
  ["lake", "Mountain lake"],
  ["lavender", "Lavender field"],
  ["snowpeaks", "Snowy peaks"],
  ["skyline", "City dusk"],
  ["bamboo", "Bamboo grove"],
  ["clouds", "Cloudscape"],
  ["autumn", "Autumn leaves"],
  ["canyon", "Red canyon"],
  ["lighthouse", "Lighthouse"],
  ["sunrise", "Sunrise"],
  ["blossom", "Cherry blossom"],
  ["moonlit", "Moonlit hills"],
  ["savanna", "Savanna"],
  ["glacier", "Glacier"],
  ["rain", "Rainy day"],
];

/** "none" for no background, a scene id for that scene, or null to follow the account's My Day background. Anything else is ignored. */
export function readBackgroundChoice(storage) {
  try {
    const value = storage?.getItem(storageKey);
    return value === "none" || sceneNames.some(([id]) => id === value) ? value : null;
  } catch {
    return null;
  }
}

export function writeBackgroundChoice(storage, choice) {
  try {
    if (choice) storage?.setItem(storageKey, choice);
    else storage?.removeItem(storageKey);
  } catch {
    // Storage can be full or blocked; the choice then lasts until the page is closed.
  }
}
