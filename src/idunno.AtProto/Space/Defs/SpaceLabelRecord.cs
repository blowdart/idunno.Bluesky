// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Represents a permissioned label stored as a record in a space.</summary>
/// <remarks>
/// <para>A label applies only within the space containing its target. The author is identified by the containing
/// repository, not a signed-label source field. This is not a public signed label and must not be distributed through
/// public label subscriptions. Space moderation policy, label removal and viewer authorization belong to the application.</para>
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(SpaceLabelRecord), "com.atproto.label.record")]
public record SpaceLabelRecord : AtProtoRecord
{
    /// <summary>Gets the target resource URI.</summary>
    /// <value>The URI whose space must match the space containing this label.</value>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public required Uri Uri
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>Gets the label's value.</summary>
    /// <value>The short label name, at most 128 UTF-8 bytes.</value>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The value exceeds 128 UTF-8 bytes.</exception>
    [JsonRequired]
    [JsonPropertyName("val")]
    public required string Value
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetUtf8Length(), 128);
            field = value;
        }
    }

    /// <summary>Gets the optional content identifier restricting the target's version.</summary>
    /// <value>The target content identifier, or <see langword="null"/> for any version.</value>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Cid? Cid { get; init; }

    /// <summary>Gets the label's creation timestamp.</summary>
    /// <value>The time at which the label was created.</value>
    [JsonRequired]
    [JsonPropertyName("cts")]
    public required DateTimeOffset CreationTimestamp { get; init; }

    /// <summary>Gets the optional expiry timestamp.</summary>
    /// <value>The time at which the label no longer applies, or <see langword="null"/> when it does not expire.</value>
    [JsonPropertyName("exp")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ExpiresAt { get; init; }
}
