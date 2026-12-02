// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Authentication;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Creates a signed OAuth client attestation for a space authority.</summary>
public static class SpaceClientAttestation
{
    /// <summary>Signs a short-lived client-attestation JWT with an OAuth client signing key.</summary>
    /// <param name="clientId">The client ID published in the application's OAuth metadata.</param>
    /// <param name="audience">The intended space host audience, normally the space authority DID followed by <c>#atproto_pds</c>.</param>
    /// <param name="signingKey">The private key whose public JWK is published by the client.</param>
    /// <param name="expiresIn">The positive whole-second lifetime, or <see langword="null"/> for one minute.</param>
    /// <returns>The signed compact JWT.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="clientId"/> or <paramref name="audience"/> is empty or white space.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="expiresIn"/> is not a positive whole number of seconds.</exception>
    /// <remarks>
    /// <para>Publish the matching public JWK under the signing key's ID. Each call creates a new random JWT ID.
    /// The caller is responsible for sending the attestation only to its intended authority.</para>
    /// </remarks>
    public static string Create(string clientId, string audience, OAuthClientSigningKey signingKey, TimeSpan? expiresIn = null) =>
        Create(clientId, audience, signingKey, expiresIn, TimeProvider.System);

    /// <summary>Creates an attestation using the supplied clock for deterministic lifetime checks.</summary>
    internal static string Create(
        string clientId,
        string audience,
        OAuthClientSigningKey signingKey,
        TimeSpan? expiresIn,
        TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);
        ArgumentNullException.ThrowIfNull(signingKey);
        TimeSpan lifetime = expiresIn ?? TimeSpan.FromMinutes(1);
        if (lifetime <= TimeSpan.Zero || lifetime.Ticks % TimeSpan.TicksPerSecond != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(expiresIn), "The lifetime must be a positive whole number of seconds.");
        }

        return signingKey.CreateSpaceClientAttestation(
            clientId: clientId,
            audience: audience,
            now: clock.GetUtcNow(),
            lifetimeSeconds: lifetime.Ticks / TimeSpan.TicksPerSecond);
    }
}
