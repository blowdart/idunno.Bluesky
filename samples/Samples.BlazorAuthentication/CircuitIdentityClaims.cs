// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Claims;

namespace Samples.BlazorAuthentication;

/// <summary>
/// Reads the private sign-in metadata required by the Blazor circuit sample.
/// </summary>
internal static class CircuitIdentityClaims
{
    private const string RecordKeyClaimType = "urn:bluesky:aspnet:record-key";
    private const string RevisionClaimType = "urn:bluesky:aspnet:record-revision";

    /// <summary>
    /// Tries to read the sign-in record key from an identity.
    /// </summary>
    /// <param name="identity">The identity to inspect.</param>
    /// <param name="recordKey">The record key when the identity carries valid metadata.</param>
    /// <returns><see langword="true"/> if the identity carries a valid key; otherwise, <see langword="false"/>.</returns>
    internal static bool TryGetRecordKey(ClaimsIdentity identity, out Guid recordKey) =>
        Guid.TryParseExact(identity.FindFirst(RecordKeyClaimType)?.Value, "N", out recordKey);

    /// <summary>
    /// Reads the current revision from an identity.
    /// </summary>
    /// <param name="identity">The identity to inspect.</param>
    /// <returns>The record revision.</returns>
    /// <exception cref="InvalidOperationException">The identity does not carry a valid revision.</exception>
    internal static long GetRevision(ClaimsIdentity identity)
    {
        if (!long.TryParse(
            identity.FindFirst(RevisionClaimType)?.Value,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out long revision) ||
            revision < 0)
        {
            throw new InvalidOperationException("The circuit identity has no valid sign-in record revision.");
        }

        return revision;
    }
}
