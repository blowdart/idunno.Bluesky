CREATE TABLE IF NOT EXISTS "idunno_bluesky_identities"
(
    "Did" TEXT NOT NULL COLLATE BINARY,
    "Identity" BLOB NOT NULL,
    "ExpiresAtUtcTicks" INTEGER NOT NULL,
    PRIMARY KEY ("Did")
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_identities_ExpiresAtUtcTicks"
    ON "idunno_bluesky_identities" ("ExpiresAtUtcTicks");

CREATE TABLE IF NOT EXISTS "idunno_bluesky_refresh_locks"
(
    "Did" TEXT NOT NULL COLLATE BINARY,
    "LockToken" TEXT NOT NULL COLLATE BINARY,
    "ExpiresAtUtcTicks" INTEGER NOT NULL,
    PRIMARY KEY ("Did")
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_refresh_locks_ExpiresAtUtcTicks"
    ON "idunno_bluesky_refresh_locks" ("ExpiresAtUtcTicks");

CREATE TABLE IF NOT EXISTS "idunno_bluesky_correlation_states"
(
    "CorrelationId" BLOB NOT NULL,
    "State" TEXT NOT NULL,
    "ExpiresAtUtcTicks" INTEGER NOT NULL,
    PRIMARY KEY ("CorrelationId")
) WITHOUT ROWID;

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_correlation_states_ExpiresAtUtcTicks"
    ON "idunno_bluesky_correlation_states" ("ExpiresAtUtcTicks");

CREATE TABLE IF NOT EXISTS "idunno_bluesky_schema_migrations"
(
    "Version" INTEGER NOT NULL,
    "AppliedAtUtc" TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%fZ', 'now')),
    PRIMARY KEY ("Version")
) WITHOUT ROWID;

INSERT OR IGNORE INTO "idunno_bluesky_schema_migrations" ("Version") VALUES (1);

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
