// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Actor;

/// <summary>
/// Represents the verification information about the user this record is attached to.
/// </summary>
public sealed record VerificationState
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VerificationState"/> class.
    /// </summary>
    /// <param name="verifications">The verifications issued by trusted verifiers.</param>
    /// <param name="verifiedStatusString">The account's verified status as a Lexicon value.</param>
    /// <param name="trustedVerifierStatusString">The account's trusted-verifier status as a Lexicon value.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="verifications"/> contains a <see langword="null"/> entry.</exception>
    [JsonConstructor]
    public VerificationState(ICollection<VerificationView> verifications, string verifiedStatusString, string trustedVerifierStatusString)
    {
        ArgumentNullException.ThrowIfNull(verifications);
        ArgumentNullException.ThrowIfNull(verifiedStatusString);
        ArgumentNullException.ThrowIfNull(trustedVerifierStatusString);

        Verifications = verifications;
        VerifiedStatusString = verifiedStatusString;
        TrustedVerifierStatusString = trustedVerifierStatusString;
    }

    /// <summary>
    /// All verifications issued by trusted verifiers on behalf of this user. Verifications by untrusted verifiers are not included.
    /// </summary>
    /// <exception cref="ArgumentNullException">The collection is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The collection contains a <see langword="null"/> entry.</exception>
    [JsonInclude]
    [JsonRequired]
    public ICollection<VerificationView> Verifications
    {
        get;

        init
        {
            ArgumentNullException.ThrowIfNull(value);

            List<VerificationView> verifications = [.. value];
            if (verifications.Any(verification => verification is null))
            {
                throw new ArgumentException("Verifications cannot contain null entries.", nameof(value));
            }

            field = verifications.AsReadOnly();
        }
    }

    /// <summary>
    /// Gets the account's verified status as the original Lexicon value.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonPropertyName("verifiedStatus")]
    [JsonRequired]
    public string VerifiedStatusString
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Gets the account's trusted-verifier status as the original Lexicon value.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonPropertyName("trustedVerifierStatus")]
    [JsonRequired]
    public string TrustedVerifierStatusString
    {
        get;
        init => field = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>
    /// Gets the user's status as a verified account.
    /// </summary>
    /// <remarks>
    /// <para>A status this library does not recognize is reported as <see cref="VerificationStatus.Unknown"/>.</para>
    /// </remarks>
    [JsonIgnore]
    public VerificationStatus VerifiedStatus => ToVerificationStatus(VerifiedStatusString);

    /// <summary>
    /// Gets the user's status as a trusted verifier.
    /// </summary>
    /// <remarks>
    /// <para>A status this library does not recognize is reported as <see cref="VerificationStatus.Unknown"/>.</para>
    /// </remarks>
    [JsonIgnore]
    public VerificationStatus TrustedVerifierStatus => ToVerificationStatus(TrustedVerifierStatusString);

    private static VerificationStatus ToVerificationStatus(string status) => status switch
    {
        "valid" => VerificationStatus.Valid,
        "invalid" => VerificationStatus.Invalid,
        "none" => VerificationStatus.None,
        _ => VerificationStatus.Unknown
    };
}

/// <summary>
/// Values for VerifiedStatus and TrustedVerifierStatus in a <see cref="VerificationState"/>.
/// </summary>
public enum VerificationStatus
{
    /// <summary>
    /// The verification status is unknown, or the status cannot be mapped to a <see cref="VerificationStatus"/> value.
    /// </summary>
    Unknown = 0,

    /// <summary>
    /// The status is valid.
    /// </summary>
    Valid,

    /// <summary>
    /// The status is invalid.
    /// </summary>
    Invalid,

    /// <summary>
    /// There is no status.
    /// </summary>
    None
}