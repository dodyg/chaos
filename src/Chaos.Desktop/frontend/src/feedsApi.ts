import type { feedsRpc } from "#neoastra";

export type FeedsApi = Pick<
  typeof feedsRpc,
  "list" | "items" | "subscribe" | "unsubscribe" | "unsubscribeMany" | "refresh" | "setSettings" | "previewOpml" | "importOpml"
>;

export const intervalChoices = [1, 5, 10, 15, 30, 60, 120, 360, 720, 1440];

export const intervalText = (minutes: number) =>
  minutes < 60
    ? `${minutes} minute${minutes === 1 ? "" : "s"}`
    : minutes === 60
      ? "1 hour"
      : minutes % 60 === 0 && minutes < 1440
        ? `${minutes / 60} hours`
        : "24 hours";
