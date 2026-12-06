// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Actor;

/// <summary>
/// An individual verification for an associated subject.
/// </summary>
public sealed record VerificationView
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VerificationView"/> class.
    /// </summary>
    /// <param name="issuer">The identifier of the actor who issued the verification.</param>
    /// <param name="uri">The URI of the verification record.</param>
    /// <param name="isValid"><see langword="true"/> if the verification passes validation; otherwise, <see langword="false"/>.</param>
    /// <param name="createdAt">The time the verification was created.</param>
    /// <param name="issuerDisplayName">The optional display name of the issuer.</param>
    /// <param name="issuerHandle">The optional handle of the issuer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="issuer"/> or <paramref name="uri"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public VerificationView(
        Did issuer,
        AtUri uri,
        bool isValid,
        DateTimeOffset createdAt,
        string? issuerDisplayName,
        Handle? issuerHandle)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentNullException.ThrowIfNull(uri);

        Issuer = issuer;
        Uri = uri;
        IsValid = isValid;
        CreatedAt = createdAt;
        IssuerDisplayName = issuerDisplayName;
        IssuerHandle = issuerHandle;
    }

    /// <summary>
    /// Gets the actor who issued the verification.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public Did Issuer { get; init; }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the verification record.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public AtUri Uri { get; init; }

    /// <summary>
    /// Gets a flag indicating whether the verification passes validation.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public bool IsValid { get; init; }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> when the verification was created.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Gets the display name of the actor who issued the verification.
    /// </summary>
    [JsonInclude]
    public string? IssuerDisplayName { get; init; }

    /// <summary>
    /// Gets the <see cref="Handle"/> of the actor who issued the verification.
    /// </summary>
    public Handle? IssuerHandle { get; init; }
}