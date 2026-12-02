// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Authenticates a Spaces repository commit against its response MAC.</summary>
public static class SpaceCommitVerifier
{
    /// <summary>Verifies the requested repository, space and commit MAC.</summary>
    /// <param name="commit">The returned repository commit.</param>
    /// <param name="space">The requested space reference.</param>
    /// <param name="repo">The requested repository DID.</param>
    /// <param name="keyShare">The ephemeral public key sent with the MAC request.</param>
    /// <param name="secret">The request-specific HPKE shared secret.</param>
    /// <param name="headers">The response authentication headers.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="SpaceRepoVerificationException">The commit version, identity or digest is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <remarks>
    /// <para>The caller owns the secret and must protect and erase it. A MAC authenticates this response for the
    /// requester, but does not encrypt it or prove the completeness of an operation history.</para>
    /// </remarks>
    public static void Verify(
        SpaceCommit commit,
        SpaceAtUri space,
        Did repo,
        Did keyShare,
        ReadOnlySpan<byte> secret,
        HttpResponseHeaders headers)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(keyShare);
        ArgumentNullException.ThrowIfNull(headers);
        SpaceCommitResponseMac.Verify(
            headers: headers,
            keyShare: keyShare,
            secret: secret,
            space: space,
            repo: repo,
            commit: commit);
    }
}
