// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Plc;

/// <summary>Represents a <c>plc_operation</c>, which creates or updates a PLC DID.</summary>
/// <remarks>
/// <para>A genesis operation in the current format is an <see cref="Update"/> whose <see cref="Prev"/> is <see langword="null"/>.</para>
/// <para>The keys, verification methods, aliases, and signature are unsanitized strings chosen by the DID controller. They may contain
/// control characters, terminal escape sequences, line breaks, or bidirectional formatting characters. Escape or replace these before
/// display or logging.</para>
/// </remarks>
public sealed class Update : PlcOperation
{
    /// <summary>Initializes a new instance of the <see cref="Update"/> class.</summary>
    /// <param name="rotationKeys">The priority-ordered rotation keys.</param>
    /// <param name="verificationMethods">The verification methods, keyed by identifier.</param>
    /// <param name="alsoKnownAs">The priority-ordered alias URIs.</param>
    /// <param name="services">The services, keyed by identifier.</param>
    /// <param name="prev">The previous operation's CID, or <see langword="null"/> for a genesis operation.</param>
    /// <param name="signature">The base64url-encoded signature.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    internal Update(
        IReadOnlyList<string> rotationKeys,
        IReadOnlyDictionary<string, string> verificationMethods,
        IReadOnlyList<string> alsoKnownAs,
        IReadOnlyDictionary<string, Service> services,
        Cid? prev,
        string signature,
        string rawJson) : base(rawJson)
    {
        RotationKeys = rotationKeys;
        VerificationMethods = verificationMethods;
        AlsoKnownAs = alsoKnownAs;
        Services = services;
        Prev = prev;
        Signature = signature;
    }

    /// <summary>Gets the keys that control the DID, in priority order.</summary>
    /// <value>The <c>did:key</c> encoded rotation keys, as reported.</value>
    public IReadOnlyList<string> RotationKeys { get; }

    /// <summary>Gets the verification methods published in the DID document.</summary>
    /// <value>The <c>did:key</c> encoded keys, keyed by identifier without a <c>#</c> prefix.</value>
    public IReadOnlyDictionary<string, string> VerificationMethods { get; }

    /// <summary>Gets the aliases for the DID, in priority order.</summary>
    /// <value>The alias URIs, such as an <c>at://</c> handle URI. Handles are not verified.</value>
    public IReadOnlyList<string> AlsoKnownAs { get; }

    /// <summary>Gets the services published in the DID document.</summary>
    /// <value>The services, keyed by identifier without a <c>#</c> prefix.</value>
    public IReadOnlyDictionary<string, Service> Services { get; }

    /// <summary>Gets the CID of the operation this operation follows.</summary>
    /// <value>The previous operation's CID, or <see langword="null"/> for a genesis operation.</value>
    public Cid? Prev { get; }

    /// <summary>Gets the operation's signature.</summary>
    /// <value>The base64url-encoded signature. It has not been verified.</value>
    public string Signature { get; }
}
