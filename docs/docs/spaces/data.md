# Spaces data and records

[Spaces overview](index.md) · [Getting started](getting-started.md) · [Access and authentication](access.md)

## Spaces, collections and record addresses

A space type is a Lexicon whose main definition has `"type": "space"`. It declares the collections intended for that type and the space-key rule. A collection still has its own record Lexicon. For example, these **illustrative, unpublished** definitions describe a personal notes space and its records:

```json
{
  "lexicon": 1,
  "id": "com.example.notes",
  "defs": {
    "main": {
      "type": "space",
      "key": "any",
      "title": "Notes",
      "collections": ["com.example.note"]
    }
  }
}
```

```json
{
  "lexicon": 1,
  "id": "com.example.note",
  "defs": {
    "main": {
      "type": "record",
      "key": "tid",
      "record": {
        "type": "object",
        "required": ["text", "createdAt"],
        "properties": {
          "text": { "type": "string" },
          "createdAt": { "type": "string", "format": "datetime" }
        }
      }
    }
  }
}
```

Use a namespace you control and publish the Lexicons for an interoperable application. A `literal:self` key would identify one space of that type per authority; an unrestricted key allows multiple named instances. The [official Spaces data guide](https://atproto.com/guides/spaces-data) explains space-type Lexicons.

A space reference identifies the authority, space type, and space key:

```text
at:space/{authority}/{spaceType}/{skey}
```

A record address additionally identifies its **author**, collection and record key:

```text
at:space/{authority}/{spaceType}/{skey}/{author}/{collection}/{rkey}
```

The authority and author can be different DIDs. For example, Alice can administer the space while Bob's record lives in Bob's space repository on Bob's PDS. `SpaceAtUri` models these addresses. A method accepting a space reference rejects a full record URI; a record read needs the full record URI. Each record belongs to one space, not to an arbitrary set of per-record permission lists.

## Creating and managing a space

Create the space before writing records to it; otherwise the service can return `SpaceNotFound`. Pass the space type and a typed policy to `AtProtoAgent.CreateSpace`. The SDK serializes the policy's Lexicon `$type` discriminator.

Given an authenticated `agent` and a `cancellationToken`, this fragment creates a personal bookmark space:

```csharp
PersonalSpacePolicy policy = new();

AtProtoHttpResult<SpaceAtUri> result = await agent.CreateSpace(
    spaceType: "app.bsky.bookmark",
    policy: policy,
    cancellationToken: cancellationToken);

if (result.Succeeded)
{
    SpaceAtUri space = result.Result;
}
```

The optional key (`skey`) lets the caller choose a stable space key; when omitted, the service generates one. Choose a key consistent with the space-type Lexicon. See [policies and membership](access.md#policy-and-membership) for personal, member and managed policies, including preservation of unknown policy types.

`GetSpace` retrieves a space's policy, and `ListSpaces` returns an authenticated, paginated list filtered optionally by owner DID or space-type NSID. The list limit defaults to 50 and may be set from 1 to 100. `UpdateSpace` replaces the policy; changing its type discards the previous policy's state. `DeleteSpace` removes the space and its authority repository. These methods do not provide access to the records inside a space.

## Custom record DTOs and source-generated JSON

Custom records derive from `AtProtoRecord` in `idunno.AtProto.Repo`. Match the Lexicon's JSON names and include the correct `$type`. The following `Note.cs` corresponds to the illustrative record above; it is also used by the [getting-started walkthrough](getting-started.md):

```csharp
using System.Text.Json.Serialization;

using idunno.AtProto.Repo;

/// <summary>Contains one note in the example notes space.</summary>
/// <param name="Text">The note's text.</param>
/// <param name="CreatedAt">The creation timestamp.</param>
[JsonPolymorphic]
[JsonDerivedType(typeof(Note), "com.example.note")]
internal record Note(
    [property: JsonRequired] string Text,
    [property: JsonRequired] DateTimeOffset CreatedAt) : AtProtoRecord;
```

Keep the concrete record non-sealed: `System.Text.Json` does not support this polymorphism metadata on sealed types. The concrete type's attributes ensure direct serialization writes the discriminator; base-type registration is a separate concern when using polymorphic reads through your own base types.

Add a source-generation context in `NotesJsonContext.cs`:

```csharp
using System.Text.Json.Serialization;

using idunno.AtProto.Repo;

/// <summary>Provides metadata for note values and typed repository envelopes.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(AtProtoRepositoryRecord<Note>))]
internal sealed partial class NotesJsonContext : JsonSerializerContext;
```

Register both the value and the closed `AtProtoRepositoryRecord<Note>` envelope if you deserialize typed repository responses. Register any additional request/response DTOs your own code serializes as well. The SDK's configured serialization does not rely on reflection fallback. Compose the custom metadata with the protocol options:

```csharp
JsonSerializerOptions jsonOptions = AtProtoJsonSerializerOptions.Create(
    options => options.TypeInfoResolverChain.Insert(0, NotesJsonContext.Default));
```

This fragment additionally uses `System.Text.Json` and `idunno.AtProto`. Pass these options to the write overloads that accept `jsonSerializerOptions`. Do not assume a generic convenience overload discovers your DTO metadata. See [source generation, AOT and trimming](../sourceGeneration.md) for deployment considerations; custom metadata alone does not remove every trimming annotation on an API.

For an untyped space read, deserialize only its record value with these options, for example `record.Value?.Deserialize<Note>(jsonOptions)`. JSON deserialization and CID verification are not substitutes for validating the record against its Lexicon and your application's constraints.

### Typed schemas and validation

`SpaceRecordSchema<TRecord>` combines a collection NSID, source-generated `JsonTypeInfo<TRecord>` and a required validator returning `System.ComponentModel.DataAnnotations.ValidationResult` failures. The validator must implement the Lexicon and application constraints, including nested values; successful deserialization alone is not schema validation. Configure polymorphic record metadata to accept out-of-order metadata properties, as above: JSON objects do not require `$type` to be their first property.

```csharp
SpaceRecordSchema<Note> notes = new(
    collection: new Nsid("com.example.note"),
    typeInfo: NotesJsonContext.Default.Note,
    validate: note => string.IsNullOrWhiteSpace(note.Text)
        ? [new System.ComponentModel.DataAnnotations.ValidationResult("Text is required.", [nameof(Note.Text)])]
        : []);

await using SpaceSession session = agent.BeginSpaceSession(
    space,
    new SpaceSessionOptions { Schema = new SpaceSchema(notes) });
AtProtoHttpResult<AtProtoRepositoryRecord<Note>> typed =
    await session.GetRecordData(recordUri, notes, cancellationToken);
```

`GetRecordData` verifies the raw response before checking that its original `$type` equals the collection, deserializing and validating it. HTTP failures remain failed results; invalid typed data throws `ValidationException` rather than returning a successful typed value. This helper constructs the repository envelope locally, so it only needs the concrete record's metadata; register the closed envelope too if you separately serialize or deserialize it.

`SpaceSchema.Classify` and `SpaceRecordSchema.Classify` return `Valid`, `Invalid` (with errors) or, for an unregistered collection, `UnknownCollection`. A valid classification exposes the typed `AtProtoRecord` in `Value`; use type patterns to access registered DTOs. Session `AllRecordsAsync` attaches this classification as `item.Validation`, retaining raw invalid and unknown records instead of discarding them. With no registry, every collection is unknown. Local schema validity is separate from CID/MAC verification and is not server authorization.

## Writing records

`CreateSpaceRecord`, `PutSpaceRecord`, and `DeleteSpaceRecord` operate on a space reference and the authenticated account's repository. The `space` argument must address the space itself, not a record URI. Record values must follow their Lexicon and include the appropriate `$type` discriminator.

Given an authenticated `agent`, a space reference `space`, the `jsonOptions` above, and a `cancellationToken`:

```csharp
Note note = new("A note for this space", DateTimeOffset.UtcNow);
AtProtoHttpResult<CreateRecordResult> created = await agent.CreateSpaceRecord(
    space: space,
    record: note,
    jsonSerializerOptions: jsonOptions,
    collection: new Nsid("com.example.note"),
    rkey: TimestampIdentifier.Next(),
    validate: false,
    cancellationToken: cancellationToken);
```

This development example disables server Lexicon validation for an unpublished example type. That does not publish the Lexicon, validate your inputs, or bypass authorization. Use a published schema and appropriate validation settings for a deployed application.

`ApplySpaceWrites` applies a batch of create, update and delete operations to a space in one request. Empty batches are allowed. The service does not return a commit for space writes, so `ApplyWritesResults.Commit` is always `null`, and the lexicon has no `swapCommit` check. Create and update results expose the validation status when supplied.

These are separate from the public-repository `CreateRecord`, `PutRecord`, and `DeleteRecord` methods. Space records are permissioned; do not pass space URIs to general repository operations or assume that public repository reads can access them.

## Authenticated record reads

Use an explicitly owned `SpaceCredential`, or let a `SpaceSession` manage one; see [access and authentication](access.md#space-credentials-and-authenticated-reads).

`GetSpaceRecord` signs the credential and exact repository audience using HTTP Message Signatures. It requests a response MAC using a fresh ephemeral P-256 key, derives the export-only HPKE secret using platform ECDH and HKDF, and checks the response's MAC, requested URI and canonical DAG-CBOR CID before returning the original record value. No additional cryptography package is required. The original JSON is hashed without normalizing embedded alpha-era URI strings.

The MAC authenticates this response; it is not transferable authorship proof and does not encrypt the record. The [proof limitations](access.md#credential-proofs-and-client-attestations) and [typed verification exceptions](access.md#verification-failures-versus-http-errors) apply.

`ListSpaceRecords` supports an optional collection, limit (1–1000, default 50), cursor and `excludeValues`. It sends the same credential proof and checks supplied values against their CIDs, but **the beta protocol defines no response MAC for listings**. The listing's CIDs, authorship and completeness are not authenticated. Use `GetSpaceRecord` to authenticate individual returned identities; doing so still cannot prove listing completeness.

Read each author's repository separately; a collection listing is not automatically a space-wide aggregate. Discover repositories through the [writer set](sync.md#discovering-writers), follow every page, and apply your app's own viewing permissions before returning an aggregate.

## Blobs

Upload blobs using the normal upload API, then reference them from space records. Do not assume a public blob URL provides permissioned access.

`GetSpaceBlob` streams a blob referenced by a repository in the space, and `ListSpaceBlobs` pages through its blob CIDs (limit 1–1000, default 500). Both sign the request with the space credential and the repository DID as audience. When using a `SpaceSession`, `GetBlob` and `ListBlobs` use its managed credential, except for the [own-account read path](access.md#agent-managed-session).

### Where the blob CID comes from

Take the CID from the blob reference in a record you read with `GetSpaceRecord`. That record is MAC-verified, so its blob reference is the authenticated link between the record and the blob's bytes:

```csharp
AtProtoHttpResult<AtProtoRepositoryRecord> record = await agent.GetSpaceRecord(recordUri, credential);
if (!record.Succeeded)
{
    return;
}

// "image" is the record's blob property, as defined by its Lexicon:
// { "$type": "blob", "ref": { "$link": "bafkrei..." }, "mimeType": "image/png", "size": 1234 }
Blob? image = record.Result.Value?["image"]?.Deserialize<Blob>(AtProtoJsonSerializerOptions.Default);
if (image is null)
{
    return;
}

SpaceAtUri space = new(recordUri.SpaceDid, recordUri.SpaceType, recordUri.SpaceKey);
AtProtoHttpResult<BlobContent> blob = await agent.GetSpaceBlob(
    space: space,
    repo: recordUri.AuthorDid!,
    cid: image.Reference.Link,
    credential: credential);
```

Fetch the blob from the repository of the record's author. This example uses `System.Text.Json`, `idunno.AtProto`, `idunno.AtProto.Repo` and `idunno.AtProto.Sync`. With a `SpaceSession`, call `session.GetRecord` and then `session.GetBlob(repo, image.Reference.Link)`. If your record type is registered with your own serializer context, deserialize the whole value and read its `Blob` property instead.

Do not use a CID from `ListSpaceBlobs` as a trust source. The listing has no response MAC or completeness guarantee; a listed CID shows only that the server says it holds the blob, not that any record in the space references it. Use listings for sync, mirroring or garbage collection.

### Blob verification

The CID must be a raw blob CID (CIDv1, raw codec, SHA-256); any other CID throws `ArgumentException` before a request is sent. The returned stream hashes the bytes as you read them and checks them against the CID when it reaches the end of the stream. A mismatch throws `SpaceRepoVerificationException` (code `InvalidSpaceRepo`) from the final read, is recorded as a [verification failure](../metrics.md) with operation `get_blob`, and every later read throws again.

The bytes are therefore only verified once the stream has been read to the end without an exception; `CopyToAsync` does this. If you dispose the stream early, the blob was never verified. Do not display, cache or forward bytes until verification succeeds: for example, copy to a temporary file, then promote it after the copy completes.

Verification proves the bytes match the CID; it does not prove the CID belongs to the space. That trust comes from the MAC-verified record holding the blob reference.

Dispose each returned `BlobContent` after consuming its stream; its content type and length come from the server and are untrusted. A blob stream already returned by a session remains caller-owned and must be disposed even if the session ends.

## Permissioned moderation labels

`SpaceLabelRecord` models [`com.atproto.label.record`](https://github.com/bluesky-social/atproto/blob/675396f349891c9a153a0046d35c86ec7032bc82/lexicons/com/atproto/label/record.json). It carries a target `Uri`, label `Value` (`val`), `CreationTimestamp` (`cts`), optional target `Cid` and optional `ExpiresAt` (`exp`). Write it with the existing space record APIs, collection `com.atproto.label.record`, and a TID record key. Both the concrete record and `AtProtoRepositoryRecord<SpaceLabelRecord>` have source-generated serializer metadata.

The containing repository identifies the labeler. This record has no public-label `src`, signature or negation fields. A moderator applies labels by writing records in the same space as the target; cross-space labels must be ignored. The application decides which labelers it trusts, applies expiry and removal, and authorizes viewers. The authority is the default labeler in the beta guidance, not an instruction to trust every writer. Account-label and negation semantics are not standardized for Spaces.

This is not `idunno.AtProto.Labels.Label`, and does not change the public labeler SDK's rejection of permissioned-space targets. Never send these labels or their target metadata to public label subscriptions. See [Moderating Spaces](https://atproto.com/guides/moderating-spaces).

## Reading alpha-era record values

Some alpha-era record values contain the older `at://{spaceDid}/space/...` form. Standard URI parsing and JSON deserialization remain strict. For a URI extracted from a record value, `SpaceAtUri.TryParseRecordValue` accepts either form and returns a normalized `at:space/...` URI. Check `IsRecord` when the Lexicon requires a space reference rather than a record URI.

For typed JSON, apply `SpaceRecordValueUriConverter` **only to the record value**, not the surrounding response or other protocol data. For example, given an untyped `AtProtoRepositoryRecord` whose `Value` is a `JsonObject`:

```csharp
JsonSerializerOptions recordValueOptions = BlueskyJsonSerializerOptions.Create(
    options => options.Converters.Add(new SpaceRecordValueUriConverter()));
Repost? value = record.Value?.Deserialize<Repost>(recordValueOptions);
```

This example uses `System.Text.Json`, `idunno.AtProto.Json`, `idunno.Bluesky`, and `idunno.Bluesky.Feed`. Use the corresponding AT Protocol options and registered record metadata for non-Bluesky types. Existing typed repository reads and record `Parse` methods use strict options; obtain the untyped value and deserialize it separately when this compatibility path is needed. The converter handles `AtUri` and `SpaceAtUri` properties, not arbitrary strings or `JsonNode` values. It does not validate the rest of the record against its Lexicon.

Normalize extracted references before comparison or indexing. Do **not** rewrite stored record JSON: changing an embedded URI changes the record's CID. Applications should migrate their own persisted URI keys and extracted backlinks to the new form. Archives exported before the update must be re-exported from an upgraded host. The opt-in legacy reader remains for migration only; beta protocol requests must use current URIs.

## Further reading

* [Official Spaces data guide](https://atproto.com/guides/spaces-data)
* [Authenticated repository synchronization](sync.md)
* [Migration archives](migration.md)
* [Endpoint implementation inventory](../endpointStatus.md)
