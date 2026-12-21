// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

namespace idunno.AtProto.Plc;

/// <summary>Represents the deprecated legacy <c>create</c> genesis operation.</summary>
/// <remarks>
/// <para>This legacy operation format is deprecated. It remains supported because directories may return it for DIDs created with it.
/// Do not use it to create new DIDs; use <see cref="Update"/> with no previous CID. See the
/// <see href="https://web.plc.directory/spec/v0.1/did-plc#did-creation">PLC specification's DID Creation section</see>.</para>
/// <para>The keys, handle, service, and signature are unsanitized strings chosen by the DID controller. They may contain control
/// characters, terminal escape sequences, line breaks, or bidirectional formatting characters. Escape or replace these before
/// display or logging.</para>
/// </remarks>
[SuppressMessage("Major Code Smell", "S1133", Justification = "Retained to read legacy create operations that directories still return.")]
[Obsolete("The legacy PLC create operation format is deprecated. Use Update for new DID creation. See https://web.plc.directory/spec/v0.1/did-plc#did-creation.")]
public sealed class Create : PlcOperation
{
    /// <summary>Initializes a new instance of the <see cref="Create"/> class.</summary>
    /// <param name="signingKey">The <c>did:key</c> encoded signing key.</param>
    /// <param name="recoveryKey">The <c>did:key</c> encoded recovery key.</param>
    /// <param name="handle">The bare handle.</param>
    /// <param name="service">The PDS URL.</param>
    /// <param name="signature">The base64url-encoded signature.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    internal Create(
        string signingKey,
        string recoveryKey,
        string handle,
        string service,
        string signature,
        string rawJson) : base(rawJson)
    {
        SigningKey = signingKey;
        RecoveryKey = recoveryKey;
        Handle = handle;
        Service = service;
        Signature = signature;
    }

    /// <summary>Gets the repository signing key.</summary>
    /// <value>The <c>did:key</c> encoded signing key, as reported.</value>
    public string SigningKey { get; }

    /// <summary>Gets the key that controls the DID.</summary>
    /// <value>The <c>did:key</c> encoded recovery key, as reported.</value>
    public string RecoveryKey { get; }

    /// <summary>Gets the handle claimed when the DID was created.</summary>
    /// <value>The bare handle, without an <c>at://</c> prefix. It is not verified.</value>
    public string Handle { get; }

    /// <summary>Gets the PDS the DID was created on.</summary>
    /// <value>The untrusted PDS URL, as reported.</value>
    public string Service { get; }

    /// <summary>Gets the operation's signature.</summary>
    /// <value>The base64url-encoded signature. It has not been verified.</value>
    public string Signature { get; }
}
