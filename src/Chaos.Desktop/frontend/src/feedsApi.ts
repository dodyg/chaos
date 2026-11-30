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

export const keepChoices = [50, 100, 250, 500, 1000, 2000, 5000];

export const expireChoices = [0, 7, 14, 30, 60, 90, 180, 365, 730];

export const keepText = (count: number) => `${count.toLocaleString()} articles`;

export const expireText = (days: number) =>
  days === 0 ? "Never" : days % 365 === 0 ? `${days / 365} year${days === 365 ? "" : "s"}` : `${days} days`;

export type FeedSettings = { refreshMinutes: number; maxItemsPerFeed: number; expireDays: number };
