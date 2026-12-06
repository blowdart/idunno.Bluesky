// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.Bluesky.Unspecced;

namespace idunno.Bluesky.AgeAssurance;

/// <summary>
/// The computed age-assurance state for an account.
/// </summary>
/// <param name="Status">The current age-assurance status.</param>
/// <param name="Access">The access level granted based on processed age-assurance data.</param>
/// <param name="LastInitiatedAt">The timestamp when the state was last updated, if available.</param>
/// <remarks>
/// <para>The Lexicon defines <c>status</c> and <c>access</c> as open string sets. The original wire values are kept in
/// <see cref="StatusValue"/> and <see cref="AccessValue"/> so unrecognized values round-trip, rather than being rewritten to
/// <c>unknown</c>.</para>
/// </remarks>
public sealed record State(
    AgeAssuranceStatus Status,
    AgeAssuranceAccess Access,
    DateTimeOffset? LastInitiatedAt)
{
    /// <summary>
    /// Creates an instance for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The placeholder values are always replaced, because the wire properties they back are required.</para>
    /// </remarks>
    [JsonConstructor]
    internal State() : this(Status: AgeAssuranceStatus.Unknown, Access: AgeAssuranceAccess.Unknown, LastInitiatedAt: null)
    {
    }

    /// <summary>
    /// Gets the current age-assurance status.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value being set is not a defined member.</exception>
    /// <remarks>
    /// <para>This is a projection of <see cref="StatusValue"/>. Values this library does not recognize are returned as
    /// <see cref="AgeAssuranceStatus.Unknown"/>, while the original string is kept in <see cref="StatusValue"/> and written back unchanged.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("statusProjection")]
    public AgeAssuranceStatus Status
    {
        get => AgeAssuranceStatusConverter.FromWireValue(StatusValue);
        init => StatusValue = AgeAssuranceStatusConverter.ToWireValue(value);
    }

    /// <summary>
    /// Gets the service-defined wire value for <see cref="Status"/>, retaining values this library does not recognize.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value being set is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("status")]
    public string StatusValue
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = AgeAssuranceStatusConverter.ToWireValue(Status);

    /// <summary>
    /// Gets the access level granted based on processed age-assurance data.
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
