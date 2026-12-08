-- Spike only: hand-written SQL is allowed in S5. S6b replaces it with generated SQL.
CREATE TABLE SyncStreams (Id TEXT PRIMARY KEY, Seq INTEGER NOT NULL);
CREATE TABLE SyncChanges (StreamId TEXT NOT NULL, Seq INTEGER NOT NULL, Payload TEXT, PRIMARY KEY (StreamId, Seq));
