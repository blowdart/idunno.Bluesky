CREATE TABLE IF NOT EXISTS `idunno_bluesky_sign_in_records`
(
    `RecordKey` VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    `Identity` LONGBLOB NOT NULL,
    `Revision` BIGINT NOT NULL,
    `ExpiresAtUtc` DATETIME(6) NOT NULL,
    PRIMARY KEY (`RecordKey`),
    INDEX `IX_idunno_bluesky_sign_in_records_ExpiresAtUtc` (`ExpiresAtUtc`)
) ENGINE = InnoDB;

CREATE TABLE IF NOT EXISTS `idunno_bluesky_record_refresh_locks`
(
    `RecordKey` VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    `LockToken` VARCHAR(32) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    `ExpiresAtUtc` DATETIME(6) NOT NULL,
    PRIMARY KEY (`RecordKey`),
    INDEX `IX_idunno_bluesky_record_refresh_locks_ExpiresAtUtc` (`ExpiresAtUtc`)
) ENGINE = InnoDB;

INSERT IGNORE INTO `idunno_bluesky_schema_migrations` (`Version`) VALUES (2);
