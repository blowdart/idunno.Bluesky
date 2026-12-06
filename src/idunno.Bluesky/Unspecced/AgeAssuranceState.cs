// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Unspecced;

/// <summary>
/// The current state of a user's age assurance.
/// </summary>
/// <param name="LastInitiatedAt">A <see cref="DateTimeOffset"/> when the age assurance process was last initiated, if any.</param>
/// <param name="Status">The current <see cref="AgeAssuranceStatus"/> of the age assurance state.</param>
/// <remarks>
/// <para>The Lexicon defines <c>status</c> as an open string set. The original wire value is kept in <see cref="StatusValue"/>
/// so an unrecognized value round-trips, rather than being rewritten to <c>unknown</c>.</para>
/// </remarks>
public sealed record AgeAssuranceState(DateTimeOffset? LastInitiatedAt, AgeAssuranceStatus Status)
{
    /// <summary>
    /// Creates an instance for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The placeholder values are always replaced, because the wire properties they back are required.</para>
    /// </remarks>
    [JsonConstructor]
    internal AgeAssuranceState() : this(LastInitiatedAt: null, Status: AgeAssuranceStatus.Unknown)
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
}
