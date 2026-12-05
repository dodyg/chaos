-- Sync only the subscription. Feeds and its downloaded items remain the local reader's cache.
CREATE TABLE FeedSubscriptions (
    Id             TEXT NOT NULL PRIMARY KEY,
    Url            TEXT NOT NULL UNIQUE,
    Title          TEXT NOT NULL,
    CreatedAtUtc   TEXT NOT NULL,
    DeletedAtUtc   TEXT NULL
);

INSERT INTO FeedSubscriptions (Id, Url, Title, CreatedAtUtc)
SELECT chaos_feed_subscription_key(Url), Url, Title, CreatedAtUtc FROM Feeds;

UPDATE SyncState SET BackfillPending = 1 WHERE Enabled = 1 AND EXISTS (SELECT 1 FROM FeedSubscriptions);

-- Older builds could advance past subscription changes they did not understand. Replay only the account stream.
UPDATE SyncStreams SET Cursor = 0 WHERE Kind = 'account' AND StreamId = (SELECT AccountId FROM SyncState WHERE Enabled = 1);

CREATE TRIGGER TR_FeedSubscriptions_Insert AFTER INSERT ON FeedSubscriptions
WHEN NEW.DeletedAtUtc IS NULL AND (SELECT Applying FROM SyncApplyState WHERE Id = 1) = 1
BEGIN
    INSERT INTO Feeds (Id, Url, Title, CreatedAtUtc)
    VALUES (NEW.Id, NEW.Url, NEW.Title, NEW.CreatedAtUtc)
    ON CONFLICT (Url) DO UPDATE SET Title = excluded.Title; END;

CREATE TRIGGER TR_FeedSubscriptions_Update AFTER UPDATE ON FeedSubscriptions
WHEN NEW.DeletedAtUtc IS NULL AND (SELECT Applying FROM SyncApplyState WHERE Id = 1) = 1
BEGIN
    INSERT INTO Feeds (Id, Url, Title, CreatedAtUtc)
    VALUES (NEW.Id, NEW.Url, NEW.Title, NEW.CreatedAtUtc)
    ON CONFLICT (Url) DO UPDATE SET Title = excluded.Title; END;

CREATE TRIGGER TR_FeedSubscriptions_Unsubscribe AFTER UPDATE OF DeletedAtUtc ON FeedSubscriptions
WHEN NEW.DeletedAtUtc IS NOT NULL AND (SELECT Applying FROM SyncApplyState WHERE Id = 1) = 1
BEGIN DELETE FROM Feeds WHERE Url = NEW.Url; END;
