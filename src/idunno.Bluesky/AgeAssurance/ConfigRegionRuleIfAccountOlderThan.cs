// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.AgeAssurance;

/// <summary>
/// An assurance rule that applies to accounts created before the <paramref name="Date"/> threshold.
/// </summary>
/// <param name="Date">The <paramref name="Date"/> threshold.</param>
/// <param name="Access">The access level granted when this rule applies.</param>
/// <remarks>
/// <para>The Lexicon defines <c>access</c> as an open string set. The original wire value is kept in <see cref="AccessValue"/>
/// so an unrecognized value round-trips; <see cref="Access"/> projects it onto <see cref="AgeAssuranceAccess"/>.</para>
/// </remarks>
public sealed record ConfigRegionRuleIfAccountOlderThan(
    [property: JsonRequired] DateTimeOffset Date,
    AgeAssuranceAccess Access) : ConfigRegionRule
{
    /// <summary>
    /// Creates an instance for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The placeholder values are always replaced, because the wire properties they back are required.</para>
    /// </remarks>
    [JsonConstructor]
    internal ConfigRegionRuleIfAccountOlderThan() : this(Date: default, Access: AgeAssuranceAccess.Unknown)
    {
    }

    /// <summary>
    /// Gets the access level granted when this rule applies.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value being set is not a defined member.</exception>
    /// <remarks>
    /// <para>This is a projection of <see cref="AccessValue"/>. Values this library does not recognize are returned as
    /// <see cref="AgeAssuranceAccess.Unknown"/>, while the original string is kept in <see cref="AccessValue"/> and written back unchanged.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("accessProjection")]
    public AgeAssuranceAccess Access
    {
        get => AgeAssuranceAccessConverter.FromWireValue(AccessValue);
        init => AccessValue = AgeAssuranceAccessConverter.ToWireValue(value);
    }

    /// <summary>
    /// Gets the service-defined wire value for <see cref="Access"/>, retaining values this library does not recognize.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value being set is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("access")]
    public string AccessValue
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = AgeAssuranceAccessConverter.ToWireValue(Access);
}
