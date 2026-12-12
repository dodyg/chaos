-- A task can be pinned to the top of its list or project page (at most six per list). The pin travels with the task as its own
-- field group, so every device and the PWA agree on what is pinned. NULL means not pinned; otherwise the instant it was pinned,
-- which also orders the pinned cards.
ALTER TABLE Tasks ADD COLUMN PinnedAtUtc TEXT NULL;
