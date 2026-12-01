-- Chaos migration 054: how long articles are kept. Both limits are the person's settings (device-local, like the rest of the reader).
-- MaxItemsPerFeed keeps the newest N articles of each feed; ExpireDays deletes articles published longer ago than that (0 = never).
ALTER TABLE FeedSettings ADD COLUMN MaxItemsPerFeed INTEGER NOT NULL DEFAULT 500 CHECK (MaxItemsPerFeed BETWEEN 10 AND 5000);
ALTER TABLE FeedSettings ADD COLUMN ExpireDays INTEGER NOT NULL DEFAULT 0 CHECK (ExpireDays BETWEEN 0 AND 3650);
