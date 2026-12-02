# Migrating Spaces and working with archives

[Spaces overview](index.md) · [Synchronization](sync.md) · [Data and record compatibility](data.md#reading-alpha-era-record-values)

## What moves

A space has authority-hosted policy and state, plus a separate space repository for each author. Moving the authority's metadata is not the same as moving every writer's records. An author may continue to use a different PDS from the authority.

```mermaid
flowchart LR
    Old["Old authority PDS"] -->|ExportSpaceMeta: policy and host-side state| Meta["Sensitive STAR metadata archive"]
    Meta -->|ImportSpaceMeta as authority| New["Destination authority PDS"]
    AuthorityRepo["Authority's space repository archive"] -->|ImportSpaceRepo as authority| New
    WriterRepo["Another writer's space repository archive"] -->|ImportSpaceRepo as that writer| WriterPDS["Writer's destination PDS"]
```

In words: import the authority metadata before its repository, then each other writer imports their own repository where needed. These are distinct archives and authenticated operations. The diagram does not represent a complete account/DID migration procedure.

## Migration archives

The space authority can call `ExportSpaceMeta` on its current PDS to stream a STAR archive containing the space policy and host-side state. Dispose the returned stream. On the destination PDS, authenticate as the authority and pass the archive bytes to `ImportSpaceMeta` before importing the authority's repository with `ImportSpaceRepo`. Other writers can import their own repository archives after the space exists on the destination.

The import methods accept non-empty STAR bytes and send them unchanged; they do not validate or authenticate the archive locally. `ImportSpaceRepo` replaces the authenticated account's existing repository in that space, including records absent from the archive. The destination reports invalid archives and authorization failures through `AtErrorDetail`. Protect migration archives as sensitive data.

Before importing:

1. Establish which account, space and destination each archive is for, and retain a recoverable copy of the destination's current state if required.
2. Obtain and protect the metadata and each required repository archive. Complete verification of an authenticated repository download before trusting it; see [snapshot verification](sync.md#authenticated-repository-synchronization).
3. Use the authority account at the destination for metadata first and its repository second. Use each other author's account for that author's repository.
4. Treat repository import as replacement, not merge. A truncated or incomplete source is not a safe incremental update.
5. Check every HTTP result, and re-establish application sync state and credentials as appropriate for the moved services. Do not infer success from a locally readable archive.

This is the Spaces-specific ordering, not a replacement for the host's supported account migration, DID updates or operational recovery procedure.

## Metadata archive helpers

`SpaceMetaArchive.ReadAsync` reads a complete metadata archive into memory, checking its framing, section order and values. It disposes the input stream. `SpaceMetaArchive.WriteAsync` sorts and writes the policy state and writer sections, leaving the destination open. Neither operation authenticates the archive.

Memory use therefore grows with the metadata archive. Structural validation is not authorization, provenance, or proof that the archive represents the current authority state. Local metadata verification failures use `SpaceMetaArchiveException`; malformed common STAR framing or metadata can raise `StarParseException`. See [exception handling](access.md#verification-failures-versus-http-errors).

## Offline repository archives

For repository archives outside an authenticated endpoint, `SpaceRepoReader.OpenAsync` reads without authenticating the commit. Even after `IsIntegrityVerified` becomes `true`, independently authenticate or trust the commit before trusting the records. `SpaceRepoArchive.SerializeRecord` encodes a record and calculates its CID; `WriteAsync` writes records in caller-supplied path order without validating their contents, checking the commit digest or authenticating the commit.

`IsCommitAuthenticated` and `IsIntegrityVerified` are deliberately separate. An offline reader can verify that the complete records agree with an attacker-supplied commit without establishing who supplied that commit. Dispose readers and streams according to their ownership contracts.

STAR record CIDs are computed from the **original record bytes**, not a JSON reserialization. Do not normalize record JSON or embedded URI strings while preparing an archive: changing the bytes can change a CID and invalidate the repository's final LtHash digest. The final state comparison also does not verify lexicon schemas or referenced blob contents.

## Alpha compatibility

Extracted legacy references can be normalized with the record-value-only compatibility path described in [reading alpha-era values](data.md#reading-alpha-era-record-values). Do not apply that converter to whole protocol responses or rewrite stored record values.

Applications should migrate their persisted URI keys and extracted backlinks. Archives exported before the alpha URI update must be re-exported from an upgraded host; rewriting an old archive is not the supported migration. The SDK retains its opt-in legacy record-value reader for migration only. This does not mean beta servers accept legacy protocol URIs.

## Further reading

* [November 24 alpha migration guidance](https://github.com/bluesky-social/atproto/blob/permissioned-data/alpha-migrations/prompt-11-24-26.md)
* [Authenticated synchronization and replay boundaries](sync.md)
* [Endpoint inventory and pinned Lexicons](../endpointStatus.md)
