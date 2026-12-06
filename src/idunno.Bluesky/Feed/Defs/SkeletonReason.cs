// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Feed;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// The reason a feed generator gives for a post appearing in a <see cref="FeedSkeleton"/>.
/// </summary>
/// <remarks>
/// <para>
/// A feed generator normally returns a <see cref="SkeletonReasonRepost"/> or a <see cref="SkeletonReasonPin"/>.
/// A reason whose <c>$type</c> this library does not recognize is returned as an instance of this base type;
/// its discriminator is available in <see cref="RecordType"/> and its other properties are available in <see cref="ExtensionData"/>.
/// </para>
/// <para>This converter is public so consumer-owned source-generation contexts can construct it. Configure those contexts
/// with <see cref="BlueskyJsonSerializerOptions.Create(Action{JsonSerializerOptions})"/> so the SDK's generated contracts
/// remain available for the known reason variants.</para>
/// </remarks>
[JsonConverter(typeof(SkeletonReasonConverter))]
public record SkeletonReason
{
    /// <summary>
    /// Gets the discriminator for an unrecognized reason.
    /// </summary>
    [JsonIgnore]
    public string? RecordType { get; internal set; }

    /// <summary>
    /// Gets or sets a dictionary of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [JsonExtensionData]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Needs to be writable for json deserialization.")]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}
