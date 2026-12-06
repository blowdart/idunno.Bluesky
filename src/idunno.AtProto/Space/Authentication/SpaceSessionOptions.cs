// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Configures credential authorization and local record schemas for a space session.</summary>
public sealed class SpaceSessionOptions
{
    /// <summary>Gets or sets the collection schemas used to classify whole-space records.</summary>
    /// <value>The schema registry, or <see langword="null"/> to classify every collection as unknown.</value>
    public SpaceSchema? Schema { get; init; }

    /// <summary>Gets or sets whether the authenticated agent's account delegation is used.</summary>
    /// <value><see langword="true"/> to request account delegation when the agent is authenticated and no
    /// <see cref="AuthorizationProvider"/> is configured; otherwise, <see langword="false"/>. The default is <see langword="true"/>.</value>
    public bool UseAccountDelegation { get; init; } = true;

    /// <summary>Gets or sets the external provider for a fresh delegation and its optional client attestation.</summary>
    /// <value>A callback invoked for initial authorization, renewal and credential-rejection retries, or
    /// <see langword="null"/> to use account delegation or public authorization.</value>
    /// <remarks>
    /// <para>The provider takes precedence over <see cref="UseAccountDelegation"/> and cannot be combined with
    /// <see cref="ClientAttestationProvider"/>. It transfers ownership of the returned delegation to the session,
    /// which disposes it on success or failure. Exceptions propagate without falling back to public or account
    /// authorization. The provider owns broker transport, eligible-grant selection and cross-process replay prevention.</para>
    /// </remarks>
    public Func<CancellationToken, Task<SpaceAuthorizationProof>>? AuthorizationProvider { get; init; }

    /// <summary>Gets or sets the provider for a fresh client attestation.</summary>
    /// <value>A callback invoked before each credential authorization, or <see langword="null"/> when attestation is not used.</value>
    /// <remarks>
    /// <para>The callback should return an attestation that is valid for the authorization request. It is called for
    /// both initial credential acquisition and renewal.</para>
    /// </remarks>
    public Func<CancellationToken, Task<string>>? ClientAttestationProvider { get; init; }

    /// <summary>Gets or sets the notification callback registration sent with each credential authorization.</summary>
    /// <value>The registration to include, or <see langword="null"/> when no notification callback is registered.</value>
    public SpaceNotificationRegistration? NotificationRegistration { get; init; }
}
