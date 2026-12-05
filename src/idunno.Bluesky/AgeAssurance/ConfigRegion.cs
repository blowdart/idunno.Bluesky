// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.AgeAssurance;

/// <summary>
/// The age-assurance configuration for a specific region.
/// </summary>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code.</param>
/// <param name="MinAccessAge">The minimum age required to use Bluesky in this region.</param>
/// <param name="Rules">The ordered age-assurance rules for this region.</param>
/// <param name="RegionCode">The ISO 3166-2 region code, if the configuration is not country-wide.</param>
/// <param name="Platforms">The platforms to which this configuration applies, or <see langword="null"/> if it applies to all platforms.</param>
/// <param name="AdditionalVerificationMethods">Additional verification methods permitted in this region.</param>
/// <remarks>
/// <para>The Lexicon defines platform and verification-method values as open string sets. The original wire values are kept in
/// <see cref="PlatformValues"/> and <see cref="AdditionalVerificationMethodValues"/> so unrecognized values round-trip;
/// <see cref="Platforms"/> and <see cref="AdditionalVerificationMethods"/> project them onto their enumerations.</para>
/// </remarks>
public sealed record ConfigRegion(
    [property: JsonRequired] string CountryCode,
    [property: JsonRequired] int MinAccessAge,
    [property: JsonRequired] IReadOnlyCollection<ConfigRegionRule> Rules,
    string? RegionCode,
    IReadOnlyCollection<AgeAssurancePlatform>? Platforms,
    IReadOnlyCollection<AdditionalVerificationMethod>? AdditionalVerificationMethods)
{
    /// <summary>
    /// Creates an instance for JSON deserialization.
    /// </summary>
    /// <remarks>
    /// <para>The placeholder values for required properties are always replaced from the JSON.</para>
    /// </remarks>
    [JsonConstructor]
    internal ConfigRegion() : this(
        CountryCode: string.Empty,
        MinAccessAge: 0,
        Rules: [],
        RegionCode: null,
        Platforms: null,
        AdditionalVerificationMethods: null)
    {
    }

    /// <summary>
    /// Gets the platforms to which this configuration applies, or <see langword="null"/> if it applies to all platforms.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">A value being set is <see cref="AgeAssurancePlatform.Unknown"/>. Set <see cref="PlatformValues"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>This is a projection of <see cref="PlatformValues"/>. Values this library does not recognize are returned as
    /// <see cref="AgeAssurancePlatform.Unknown"/>, while the original strings are kept in <see cref="PlatformValues"/>.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("platformsProjection")]
    public IReadOnlyCollection<AgeAssurancePlatform>? Platforms
    {
        get => PlatformValues?.Select(AgeAssurancePlatformConverter.FromWireValue).ToList().AsReadOnly();
        init => PlatformValues = value?.Select(AgeAssurancePlatformConverter.ToWireValue).ToList().AsReadOnly();
    }

    /// <summary>
    /// Gets the service-defined wire values for <see cref="Platforms"/>, retaining values this library does not recognize.
    /// </summary>
    [JsonPropertyName("platforms")]
    public IReadOnlyCollection<string>? PlatformValues { get; init; } =
        Platforms?.Select(AgeAssurancePlatformConverter.ToWireValue).ToList().AsReadOnly();

    /// <summary>
    /// Gets additional verification methods permitted in this region.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">A value being set is <see cref="AdditionalVerificationMethod.Unknown"/>. Set <see cref="AdditionalVerificationMethodValues"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>This is a projection of <see cref="AdditionalVerificationMethodValues"/>. Values this library does not recognize are returned as
    /// <see cref="AdditionalVerificationMethod.Unknown"/>, while the original strings are kept in <see cref="AdditionalVerificationMethodValues"/>.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("additionalVerificationMethodsProjection")]
    public IReadOnlyCollection<AdditionalVerificationMethod>? AdditionalVerificationMethods
    {
        get => AdditionalVerificationMethodValues?.Select(AdditionalVerificationMethodConverter.FromWireValue).ToList().AsReadOnly();
        init => AdditionalVerificationMethodValues = value?.Select(AdditionalVerificationMethodConverter.ToWireValue).ToList().AsReadOnly();
    }

    /// <summary>
    /// Gets the service-defined wire values for <see cref="AdditionalVerificationMethods"/>, retaining values this library does not recognize.
    /// </summary>
    [JsonPropertyName("additionalVerificationMethods")]
    public IReadOnlyCollection<string>? AdditionalVerificationMethodValues { get; init; } =
        AdditionalVerificationMethods?.Select(AdditionalVerificationMethodConverter.ToWireValue).ToList().AsReadOnly();
}
