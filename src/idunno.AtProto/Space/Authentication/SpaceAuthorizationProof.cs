// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Pairs a fresh user delegation with its application's optional client attestation.</summary>
/// <param name="delegationToken">The verified, unused delegation token.</param>
/// <param name="clientAttestation">The matching application's fresh attestation, or <see langword="null"/> when not required.</param>
/// <exception cref="ArgumentNullException"><paramref name="delegationToken"/> is <see langword="null"/>.</exception>
/// <remarks>
/// <para>Returning this object from a session authorization provider transfers ownership of its delegation token to
/// the session. A provider must return fresh proofs for every invocation and retain ownership until it returns.</para>
/// </remarks>
public sealed class SpaceAuthorizationProof(SpaceDelegationToken delegationToken, string? clientAttestation = null)
{
    /// <summary>Gets the single-use delegation token.</summary>
    /// <value>The delegation token whose ownership transfers when the provider returns.</value>
    public SpaceDelegationToken DelegationToken { get; } = delegationToken ?? throw new ArgumentNullException(nameof(delegationToken));

    /// <summary>Gets the application attestation paired with this delegation.</summary>
    /// <value>The attestation JWT, or <see langword="null"/> when not required.</value>
    public string? ClientAttestation { get; } = clientAttestation;
}
