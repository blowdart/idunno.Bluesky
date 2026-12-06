// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Record;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky.Feed;

/// <summary>
/// Declares the existence and metadata of a feed generator.
/// </summary>
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true,
                 UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(Generator), typeDiscriminator: RecordType.Generator)]
public partial record Generator : BlueskyRecord
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Generator"/> class for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The serializer populates the required properties, whose presence is enforced by their JSON contracts.</para>
    /// </remarks>
    [JsonConstructor]
    public Generator()
    {
    }

    /// <summary>
    /// Gets the DID of the feed generator service.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public required Did Did { get; init; }

    /// <summary>
    /// Gets the display name of the feed generator.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the description of the feed generator, if any.
    /// </summary>
    [JsonInclude]
    public string? Description { get; init; }

    /// <summary>
    /// Gets any rich text facets applied to the description.
    /// </summary>
    [JsonInclude]
    public IReadOnlyList<Facet>? DescriptionFacets { get; init; }

    /// <summary>
    /// Gets the avatar of the feed generator, if any.
    /// </summary>
    [JsonInclude]
    public Blob? Avatar { get; init; }

    /// <summary>
    /// Gets a value indicating whether the feed generator accepts interaction feedback.
    /// </summary>
    [JsonInclude]
    public bool? AcceptsInteractions { get; init; }

    /// <summary>
    /// Gets any self-labels applied to the feed generator.
    /// </summary>
    [JsonInclude]
    public SelfLabels? Labels { get; init; }

    /// <summary>
    /// Gets the content mode of the feed generator, if any.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value being set is <see cref="GeneratorContentMode.Unknown"/>. Set <see cref="ContentModeValue"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>This is a projection of <see cref="ContentModeValue"/>. Values this library does not recognize are returned as
    /// <see cref="GeneratorContentMode.Unknown"/>, while the original string is kept in <see cref="ContentModeValue"/> and written back unchanged.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("contentModeProjection")]
    public GeneratorContentMode? ContentMode
    {
        get => ContentModeValue is null ? null : GeneratorContentModeConverter.FromWireValue(ContentModeValue);
        init => ContentModeValue = value is null ? null : GeneratorContentModeConverter.ToWireValue(value.Value);
    }

    /// <summary>
    /// Gets the service-defined wire value for the content mode, if any, retaining values this library does not recognize.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("contentMode")]
    public string? ContentModeValue { get; init; }

    /// <summary>
    /// Gets the date and time when the feed generator record was created.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public required DateTimeOffset CreatedAt { get; init; }
}
