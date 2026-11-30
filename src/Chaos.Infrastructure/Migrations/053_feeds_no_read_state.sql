-- Chaos migration 053: the feed reader does not track what was read, so the column 052 added is dropped.
ALTER TABLE FeedItems DROP COLUMN ReadAtUtc;
