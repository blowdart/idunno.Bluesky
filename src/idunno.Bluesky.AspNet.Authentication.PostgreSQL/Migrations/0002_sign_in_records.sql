CREATE TABLE IF NOT EXISTS "idunno_bluesky_sign_in_records"
(
    "RecordKey" UUID NOT NULL,
    "Identity" BYTEA NOT NULL,
    "Revision" BIGINT NOT NULL,
    "ExpiresAtUtc" TIMESTAMPTZ NOT NULL,
    PRIMARY KEY ("RecordKey")
);

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_sign_in_records_ExpiresAtUtc"
    ON "idunno_bluesky_sign_in_records" ("ExpiresAtUtc");

CREATE TABLE IF NOT EXISTS "idunno_bluesky_record_refresh_locks"
(
    "RecordKey" UUID NOT NULL,
    "LockToken" VARCHAR(32) COLLATE "C" NOT NULL,
    "ExpiresAtUtc" TIMESTAMPTZ NOT NULL,
    PRIMARY KEY ("RecordKey")
);

CREATE INDEX IF NOT EXISTS "IX_idunno_bluesky_record_refresh_locks_ExpiresAtUtc"
    ON "idunno_bluesky_record_refresh_locks" ("ExpiresAtUtc");

INSERT INTO "idunno_bluesky_schema_migrations" ("Version") VALUES (2) ON CONFLICT DO NOTHING;
