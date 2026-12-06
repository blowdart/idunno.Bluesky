# Open Lexicon unions and JSON metadata

This note is for maintainers adding or changing a Lexicon union, its variants, or the SDK's JSON
serialization infrastructure. Open unions can contain a variant that this SDK version does not know
yet. The SDK must be able to retain that variant's discriminator and data rather than losing it or
rejecting an otherwise supported response.

## What handles an open union

The union base still declares the known variants with the normal `System.Text.Json`
`[JsonPolymorphic]` and `[JsonDerivedType]` attributes. Known `$type` values are dispatched by the
built-in serializer using the selected resolver's `JsonTypeInfo.PolymorphismOptions`. There is no
separate handwritten discriminator map for the bases covered here.

Unknown variants need extra handling. `System.Text.Json` consumes `$type` as metadata, so simply
adding `[JsonExtensionData]` does not preserve an unrecognized discriminator. The SDK's existing
`TolerantPolymorphicConverter` in `src/idunno.AtProto/Json/TolerantPolymorphicConverter.cs` also
handles this case for bases implementing the public `IOpenLexiconUnion` opt-in contract:

1. The converter reads the configured contract and checks whether `$type` matches a registered
   derived type. An open-union object must have a string discriminator, except for a valid `$ref`
   object when reference preservation is enabled. A concrete subclass that inherits the marker
   and registers only itself as a derived type can also be read without `$type`: that contract
   describes a concrete object, not the enclosing union.
2. For an unknown discriminator, the metadata normalizer temporarily replaces its property name
   with a collision-free ordinary name. The built-in serializer can then materialize the base and
   put that value and the other unrecognized fields in its extension-data dictionary.
3. An `OnDeserialized` callback restores the original property names, including `$type`, before
   invoking any callback already configured for the contract. Serialization can then write the
   retained discriminator and fields from extension data.

The normalizer follows the selected contract through nested objects and collections, but treats
opaque JSON and custom-converted values as opaque. It also handles other unrecognized `$`-prefixed
metadata, which is why the implementation is shared. It does **not** substitute a second serializer
for known variants. It is nevertheless custom preprocessing, not behavior supplied by plain
`System.Text.Json`.

The converter is installed indirectly by the SDK's JSON options; the converter itself is internal.
Application-defined union bases can opt in by implementing `IOpenLexiconUnion`, providing its
readable and writable `[JsonExtensionData]` property, and supplying generated metadata for the base
and known variants. The public example is in `docs/docs/sourceGeneration.md`. An unknown variant
fails explicitly if its selected contract has no readable and writable extension-data property.

With reference preservation, normalization runs over the complete root before one built-in
deserialization operation. That is necessary for `$id` and `$ref` to share a reference resolver.
Do not deserialize each union member in a separate `JsonSerializer` operation: doing so loses
shared identity across siblings. Reference-preserving async-enumerable writes have a separate
contract-selection constraint; use the SDK's direction-specific options described below.
This does not remove System.Text.Json's parameterized-constructor restriction: reference metadata
inside a constructor argument can fail on deserialization. A chat `AddMember` log containing a
`relatedProfiles` collection is one reproducible example. Type-attached converters that start a
nested serializer call also have their own reference-resolution boundary.

Thread-gate and post-gate rules have an additional compatibility rule: **known** gate variants
discard unrecognized `$`-prefixed metadata, as they did before open-union support. Unknown gate
variants use the base and retain their discriminator and payload. The explicit
`IOpenLexiconUnionMetadataPolicy` implementation on each gate base controls this distinction without
exposing that SDK-specific compatibility rule to applications.

The retained object must still be representable by its base contract. For example, the current chat
`LogBase` contract requires `convoId` and `rev`. Do not assume that preserving an unknown
discriminator alone proves that every possible future variant can be represented.

`chat.bsky.convo.getLog` is a special case. Its `ChatLogEntriesConverter` accepts unknown entries
without those fields, exposing empty strings as the typed placeholders and retaining non-string
values in extension data. The internal `IConditionalJsonProperties` marker lets SDK JSON contract
adaptation suppress only the placeholder `convoId` and `rev` on write, both on a response and when
writing an individual returned entry. Setting either typed property on a record copy replaces the
corresponding raw extension field without mutating the original. Unknown entries read as standalone
`LogBase` values still use the ordinary required-field contract; the relaxed read applies to log pages.
With .NET 10 duplicate-property rejection enabled, the custom page converter checks the entire array,
including opaque nested values, before reading it. Keep these special cases and their tests in sync.

`Bluesky.View` and `EmbeddedBase` implement `IOpenLexiconUnion` for their own union contracts and
their union descendants, including `EmbeddedView`, `EmbeddedMediaBase`, `PostViewBase` and
`JoinLinkPreviewViewBase`. The marker is inherited. Some descendants, such as
`Chat.Group.JoinLinkView`, register only themselves so concrete serialization writes a discriminator;
their fields can nevertheless appear in a concrete Lexicon reference without `$type`. The adapter
must preserve that distinction in both its initial reader scan and its normalization pass. A value
read as the union base still requires `$type`. `RelationshipType` and `ThreadItemValue` opt in
independently because they do not derive from these bases.

`EmbeddedRecordWithMediaView.Record` hides its inherited property with the concrete
`EmbeddedRecordView` type. The Lexicon's outer `record` is a concrete reference, and its own
`record` property is the open union. Keeping the two properties backed by the same value preserves
access through `EmbeddedRecordView`, while allowing the generated serializer to read the nested
object with or without `$type`. Do not replace this with a nested serializer call: it would create a
separate reference-resolution boundary. Both record-view types use parameterless JSON constructors
and their property getters fail explicitly until their required values have been initialized.

`EmbeddedRecordView.Record`, `EmbeddedRecordWithMediaView.Record`,
`EmbeddedRecordWithMediaView.Media`, and gallery `Items` are settable so source-generated contracts
can populate an already-created object and resolve `$ref` metadata on the same reference stack.
Their `RecordForJson`, `MediaForJson`, and `ItemsForJson` properties carry the wire names and write
to the same backing values. The aliases are intentionally writable public properties because
consumer-owned source generators cannot call internal setters in the SDK on .NET 8, 9, or 10. The
settable accessors on the application-facing properties are also intentional: source-generated
contracts can emit constructor metadata for init-only properties even when those properties are
ignored, and the built-in serializer does not support reference metadata in constructor arguments.
`EmbeddedRecordWithMediaView.Record` narrows the inherited record property to the concrete nested
Lexicon reference while sharing its backing value. Keep these properties and aliases synchronized,
and test generated contracts on every supported target framework.

`Post` has a related, but distinct, source-generation requirement. Its ordinary `Text` property
has an internal setter and is ignored by JSON; `TextForJson` exposes the same value under the
wire name `text`. The public JSON constructor binds its `textForJson` parameter to that property,
requires text even for an embedded-only post, and binds the remaining values to their existing
properties. Those other properties must not have `[JsonInclude]` on their internal setters:
a consumer's source-generated metadata would otherwise emit setters that throw. Keep the
constructor parameters, the bridge, and the wire names synchronized, and retain required-field
and null validation when changing this contract. Test both direct posts and known post records
nested in consumer-generated views.

## Adding a known variant

1. Implement the variant and its wire properties according to the authoritative Lexicon. Add its
   discriminator to the union base with `[JsonDerivedType]`; keep the normal polymorphism attributes.
2. Register every required concrete type and any enclosing request, response, collection, or
   repository-record envelope in the appropriate `SourceGenerationContext`. For repository records,
   register both the concrete record and `AtProtoRepositoryRecord<TRecord>`. A base registration
   does not replace the concrete and envelope registrations.
3. If this is a newly supported open union, make its concrete base implement `IOpenLexiconUnion`
   and provide a readable and writable `[JsonExtensionData]` dictionary. Check that the base can be
   constructed from the unknown variant's wire shape without inventing fields or losing data.
4. Add tests for the known variant's concrete type and discriminator, and for an unknown variant
   with nested fields and its original `$type`. Test through the same configured options and public
   request/response path that applications use. Include required fields, invalid discriminators,
   and reference preservation where applicable.
5. Test the change with generated metadata and reflection-based JSON serialization disabled, then
   run the repository's trimming and Native AOT publish checks. A successful ordinary managed test
   does not prove that the generated contracts or native binary work.

Do not replace the standard attributes with another discriminator table: a contributor adding a
`[JsonDerivedType]` entry must not also have to discover and update a hidden map.

Some other unions are deliberately handled by type-attached converters instead of this adapter:
`MessageViewBaseConverter`, `FacetFeatureConverter`, and the gallery `ViewItemConverter`. Their
classes document the read/write mappings that must be updated when adding a known variant. Keep
the maps and generated concrete contracts in sync, and test both known and unknown variants through
the containing object rather than testing only the converter in isolation.

For gallery views, `IGalleryViewItem.TypeDiscriminator` exposes the wire discriminator for known
and unknown items. `ViewImage` also exposes its extension-data dictionary so a consumer-generated
contract retains fields added to the known image variant. `Gallery.View` has a public
parameterless JSON constructor because its existing image-only constructor does not match the
union-typed `Items` property; `[JsonRequired]` still requires `items` in JSON.

Gallery items are always written inline, even when the caller enables `ReferenceHandler.Preserve`.
System.Text.Json does not apply reference handling to values produced by a custom converter, and
every nested `JsonSerializer` call inside a converter starts its own reference resolver. Passing the
caller's reference-preserving options to that nested call would write `$id` values that collide with
the outer document and would reject `ViewImage`'s declared `$type` property as metadata. So
`ViewItemConverter` serializes known items through a cached copy of the caller's options with only
`ReferenceHandler` cleared. Consequences that maintainers must keep:

- The gallery `View` and its `items` collection still take part in the caller's reference handling,
  so a shared gallery round-trips as one instance.
- Identity between individual items is not preserved: the same `ViewImage` instance written twice
  is read back as two equal instances.
- When reference handling is enabled, `$id`, `$ref` or `$values` inside an item is rejected with
  `JsonException` on read, and on write if an item read without reference handling still carries
  them in its unknown payload or extension data.

`LexiconAuditRegressionTests` covers these cases. Apply the same approach to any other converter
that makes nested serializer calls with caller-supplied options.

### AT Protocol unions without extension data

Three `idunno.AtProto` unions cannot use `IOpenLexiconUnion`. Two have abstract bases with no
extension data in which an unknown variant could be kept; the third (`SelfLabels`) is its own only
known variant:

- `SubjectType` (moderation report subjects) uses `SubjectTypeConverter`. Known subjects are
  `StrongReference` (`com.atproto.repo.strongRef`) and `RepoReference`
  (`com.atproto.admin.defs#repoRef`); anything else is read as `UnknownSubject`, which holds the
  original JSON object and writes it back unchanged. `SubjectType` deliberately carries no
  `[JsonPolymorphic]`/`[JsonDerivedType]` attributes: those would make an unknown subject fail the
  whole report. The concrete subject types have no polymorphism attributes either, so the converter
  writes `$type` first and then the concrete object's properties.
- `SpacePolicy` uses `SpacePolicyConverter`, with `UnknownSpacePolicyConverter` for values declared
  as `UnknownSpacePolicy`. Each known policy (`PersonalSpacePolicy`, `MemberSpacePolicy`,
  `ManagedSpacePolicy`) keeps its own single-entry `[JsonPolymorphic]`/`[JsonDerivedType]` pair, so
  it reads and writes its own `$type` when serialized directly. The base carries
  `[JsonConverter(typeof(SpacePolicyConverter))]` instead of polymorphism attributes.
- `SelfLabels` (the open union behind every record's `labels` property, whose only known variant is
  `com.atproto.label.defs#selfLabels`) uses `SelfLabelsConverter`. Because the base type *is* the
  known variant, an unknown variant cannot be modelled as a subclass or through extension data:
  `SelfLabels` would write its own `$type` as well as the retained one. Changing every record's
  `Labels` property type would break callers. Instead, an unknown variant is held inside a
  `SelfLabels` instance: `IsUnknownVariant` is `true`, `UnknownTypeDiscriminator` and `UnknownVariant`
  expose the original `$type` and JSON, `Values` is empty, and the mutators (`Values` setter,
  `AddLabel`, `RemoveLabel`) throw `InvalidOperationException` rather than silently discarding the
  original value. The converter writes an unknown variant back unchanged. An object with no `$type` is read
  as known labels, matching the behavior of the polymorphism attributes it replaced. Validation
  failures (more than `MaximumLabels` values, or an over-long `val`) surface as `JsonException`.

To add a known variant to any of these unions, update **both** `Read` and `Write` in the converter, register
the concrete type in the source-generation context (`SourceGenerationContext` or
`SpaceSourceGenerationContext`), and add known, unknown and reference-handling tests through a
containing object (`SubjectTypeConverterTests`, `ModerationReportTests`, `SpacePolicyConverterTests`,
`SelfLabelsTests`).
A variant added to only one method silently reads as the unknown type or fails to write.

These converters are public because they are attached with `[JsonConverter]` and a consumer's
source-generated context must be able to construct them. Making one internal breaks consumer
contexts at compile time; `trimming/PublicApiSmoke` checks this.

All of these converters follow the inline rules above through the shared internal
`idunno.AtProto.Json.InlineUnionConverterSupport` helper: `GetInlineTypeInfo<T>` supplies the cached
reference-free options for nested calls, and `RejectReferenceMetadata` rejects `$id`, `$ref` and
`$values` inside a union value, on read and when writing a preserved unknown value, whenever the
caller enables reference handling. Use this helper in any new `idunno.AtProto` converter that makes
nested serializer calls rather than writing another copy.

## Serializer options and consumer contexts

`BlueskyJsonSerializerOptions.Default` supplies the SDK's configured, source-generated contracts
and tolerant read adapter. `BlueskyJsonSerializerOptions.Create(...)` allows configuration before
the adapter is finalized. Keep the SDK resolver available when adding a consumer-owned
`JsonSerializerContext`; consumer metadata for an outer object does not automatically provide
every nested SDK type or converter dependency.

Source generation occurs in the consumer's assembly. A converter referenced by `[JsonConverter]`
must therefore be accessible there, and an `[JsonConstructor]` inaccessible to that assembly
cannot be used to construct its generated contract. Tests in an SDK friend assembly can hide these
problems. When changing a reachable union graph, exercise it from the non-friend
`trimming/PublicApiSmoke` application with its own generated context, including known variants,
unknown variants, nested types and reference preservation. A successful build alone does not prove
the generated constructor can be invoked; execute the smoke test as well.

Plain `JsonSerializerOptions` with a consumer context does not install this adapter. Known variants
can use the ordinary polymorphism attributes, but preservation of an unknown `$type` described above
is an SDK-options behavior, not a general `System.Text.Json` guarantee. Replacing or prepending a
resolver on the mutable `Options` instance after creation can bypass contract adaptation; follow
the XML documentation for `Options`, `Create`, and
`AtProtoServer.BuildChainedTypeInfoResolverJsonSerializerOptions`.

For reference-handled async-enumerable serialization, configure matching
`BlueskyJsonSerializerOptions.CreateReadOptions(...)` and `CreateWriteOptions(...)`. The two options
instances keep the built-in serializer's direction-specific contracts separate. Test both the shared
options and separate read/write paths when changing reference or union behavior.

## Validation and maintenance

`LexiconAuditRegressionTests` covers known and unknown variants, generated contracts, malformed
discriminators, and shared references. The external `trimming/PublicApiSmoke` application exercises
the public SDK from a non-friend assembly; it is also used by the package-consumer smoke test.
Run the relevant tests on the supported target frameworks, and run
`trimTest.ps1 -RequireNativeBinary` with a working native toolchain when changing this machinery.
Confirm that the published executable is actually native and runs; merely producing trimmed managed
output is not an AOT check. Preserve any existing artifacts before running the script because it
recreates `trimming/artifacts`.

The normalizer resolves contracts supplied by the selected resolver rather than constructing closed
generic converters at runtime. Its existing resolver-snapshot and converter-shell paths do inspect
non-public `System.Text.Json` implementation details, with explicit trimming preservation. Changes
to those paths or a runtime upgrade require particular care: run the real trimming and native checks
on the supported targets, and investigate warnings rather than suppressing them to obtain a pass.
