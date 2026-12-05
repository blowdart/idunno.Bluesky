// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// A hydrated view of an Atmosphere record, with the raw records it is associated with.
/// </summary>
/// <remarks>
/// <para>This is the output of <c>app.bsky.unspecced.getAtmosphereRecordView</c> and the
/// <c>app.bsky.unspecced.getAtmosphereRecordViews#recordView</c> lexicon definition. Every property is optional: the server returns
/// an empty object when the record is missing or not visible, and returns only the associations when the record is visible but
/// cannot produce a view.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereRecordView
{
    /// <summary>
    /// Gets the hydrated view of the record, if the record supplied enough information to produce one.
    /// </summary>
    /// <remarks>
    /// <para>This is an open union. Known variants deserialize as <see cref="Embed.External.ArticleView"/>,
    /// <see cref="Embed.External.ArticlePublicationView"/>, <see cref="Embed.External.GalleryView"/> or
    /// <see cref="Embed.External.LivestreamView"/>. Unrecognized variants deserialize as a base <see cref="Bluesky.View"/> whose
    /// <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
    /// </remarks>
    public View? View { get; init; }

    /// <summary>
    /// Gets strong references to the record itself, followed by the dependency records selected for its collection, if any.
    /// </summary>
    /// <remarks>
    /// <para>Entries are index-aligned with <see cref="AssociatedRecords"/>. <see langword="null"/> entries are removed.</para>
    /// </remarks>
    public IReadOnlyCollection<StrongReference>? AssociatedRefs
    {
        get;
        init => field = value is null ? null : NullEntryFilter.WithoutNullEntries(value);
    }

    /// <summary>
    /// Gets the raw record data for each entry in <see cref="AssociatedRefs"/>, if any.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon types these records as <c>unknown</c>, so they are exposed as raw JSON for the caller to interpret.
    /// The record data is reported by the server and is untrusted.</para>
    /// </remarks>
    public IReadOnlyCollection<JsonElement>? AssociatedRecords { get; init; }
}

/// <summary>
/// Identifies an Atmosphere record to request from <c>app.bsky.unspecced.getAtmosphereRecordViews</c>.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereRecordViews#recordRef</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereRecordReference
{
    /// <summary>
    /// Creates a new instance of <see cref="AtmosphereRecordReference"/>.
    /// </summary>
    /// <param name="uri">The complete DID-based <see cref="AtUri"/> of the record, including its collection and record key.</param>
    /// <param name="cid">An optional <see cref="AtProto.Cid"/> pinning the exact record version. Omit to fetch the latest version.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public AtmosphereRecordReference(AtUri uri, Cid? cid = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        Uri = uri;
        Cid = cid;
    }

    /// <summary>
    /// Gets the complete DID-based <see cref="AtUri"/> of the record, including its collection and record key.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public AtUri Uri { get; init; }

    /// <summary>
    /// Gets an optional <see cref="AtProto.Cid"/> pinning the exact record version.
    /// </summary>
    /// <remarks>
    /// <para>When a pinned version is unavailable the server does not fall back to the latest version.</para>
    /// </remarks>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Cid? Cid { get; init; }
}
