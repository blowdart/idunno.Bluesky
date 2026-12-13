CREATE TABLE IF NOT EXISTS "idunno_bluesky_sign_in_records"
(
    "RecordKey" TEXT NOT NULL COLLATE BINARY,
    "Identity" BLOB NOT NULL,
    "Revision" INTEGER NOT NULL,
    "ExpiresAtUtcTicks" INTEGER NOT NULL,
    PRIMARY KEY ("RecordKey")
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_sign_in_records_ExpiresAtUtcTicks"
    ON "idunno_bluesky_sign_in_records" ("ExpiresAtUtcTicks");

CREATE TABLE IF NOT EXISTS "idunno_bluesky_record_refresh_locks"
(
    "RecordKey" TEXT NOT NULL COLLATE BINARY,
    "LockToken" TEXT NOT NULL COLLATE BINARY,
    "ExpiresAtUtcTicks" INTEGER NOT NULL,
    PRIMARY KEY ("RecordKey")
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_record_refresh_locks_ExpiresAtUtcTicks"
    ON "idunno_bluesky_record_refresh_locks" ("ExpiresAtUtcTicks");

INSERT OR IGNORE INTO "idunno_bluesky_schema_migrations" ("Version") VALUES (2);
