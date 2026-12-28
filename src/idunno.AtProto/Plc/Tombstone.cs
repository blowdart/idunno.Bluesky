// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Plc;

/// <summary>Represents a <c>plc_tombstone</c> operation, which deactivates a PLC DID.</summary>
/// <remarks>
/// <para>The signature is an unsanitized string chosen by the DID controller. It may contain control characters, terminal escape
/// sequences, line breaks, or bidirectional formatting characters. Escape or replace these before display or logging.</para>
/// </remarks>
public sealed class Tombstone : PlcOperation
{
    /// <summary>Initializes a new instance of the <see cref="Tombstone"/> class.</summary>
    /// <param name="prev">The previous operation's CID.</param>
    /// <param name="signature">The base64url-encoded signature.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    internal Tombstone(Cid prev, string signature, string rawJson) : base(rawJson)
    {
        Prev = prev;
        Signature = signature;
    }

    /// <summary>Gets the CID of the operation this tombstone follows.</summary>
    /// <value>The previous operation's CID.</value>
    public Cid Prev { get; }

    /// <summary>Gets the operation's signature.</summary>
    /// <value>The base64url-encoded signature. It has not been verified.</value>
    public string Signature { get; }
}
