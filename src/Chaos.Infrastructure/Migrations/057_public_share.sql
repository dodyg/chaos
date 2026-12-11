-- Public sharing. A page or pad note with a ShareToken can be read, read-only and without signing in, by anyone who has its link;
-- clearing the token stops the sharing. The token travels with the page or note so every device can show that it is public.
ALTER TABLE Pages ADD COLUMN ShareToken TEXT NULL;
ALTER TABLE ScratchPadItems ADD COLUMN ShareToken TEXT NULL;
