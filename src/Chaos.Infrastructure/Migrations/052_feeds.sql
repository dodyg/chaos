-- Chaos migration 052 (RSS reader, river of news). Everything here is device-local: each device subscribes,
-- fetches and tracks read state for itself, like the calendar cache.

CREATE TABLE Feeds (
    Id             TEXT NOT NULL PRIMARY KEY,
    Url            TEXT NOT NULL UNIQUE,
    Title          TEXT NOT NULL,
    SiteUrl        TEXT NULL,
    CreatedAtUtc   TEXT NOT NULL,
    LastAttemptUtc TEXT NULL,
    LastSuccessUtc TEXT NULL,
    LastError      TEXT NULL,
    ETag           TEXT NULL,
    LastModified   TEXT NULL
);

CREATE TABLE FeedItems (
    FeedId         TEXT NOT NULL REFERENCES Feeds(Id) ON DELETE CASCADE,
    ExternalId     TEXT NOT NULL,
    Title          TEXT NOT NULL,
    Link           TEXT NULL,
    Author         TEXT NULL,
    PublishedUtc   TEXT NOT NULL,
    Html           TEXT NULL,
    ImageUrl       TEXT NULL,
    EnclosureUrl   TEXT NULL,
    EnclosureType  TEXT NULL,
    FirstSeenUtc   TEXT NOT NULL,
    ReadAtUtc      TEXT NULL,
    PRIMARY KEY (FeedId, ExternalId)
);
CREATE INDEX IX_FeedItems_Published ON FeedItems (PublishedUtc DESC, FeedId, ExternalId);

CREATE TABLE FeedSettings (
    Id             INTEGER NOT NULL PRIMARY KEY CHECK (Id = 1),
    RefreshMinutes INTEGER NOT NULL DEFAULT 10 CHECK (RefreshMinutes BETWEEN 1 AND 1440)
);
INSERT INTO FeedSettings (Id, RefreshMinutes) VALUES (1, 10);
