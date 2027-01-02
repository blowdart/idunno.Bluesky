// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.AtProto.Jetstream.Spaces;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// The state of a <c>jetstream-spaces</c> sidecar's authorization to read a space, as reported by its status endpoint.
/// </summary>
[JsonConverter(typeof(JetstreamSpacesAuthorizationStateConverter))]
public enum JetstreamSpacesAuthorizationState
{
    /// <summary>
    /// The sidecar is waiting to be authorized.
    /// </summary>
    Pending,

    /// <summary>
    /// The sidecar holds a current credential for the space.
    /// </summary>
    Authorized,

    /// <summary>
    /// The sidecar is renewing its credential for the space.
    /// </summary>
    Renewing,

    /// <summary>
    /// The sidecar has no current need to read the space.
    /// </summary>
    Idle,

    /// <summary>
    /// The application had no grant which could authorize the sidecar.
    /// </summary>
    NoEligibleGrant,

    /// <summary>
    /// The application's grant does not have the scope the sidecar needs.
    /// </summary>
    InsufficientScope,

    /// <summary>
    /// The space is not managed by the application.
    /// </summary>
    SpaceNotManaged,

    /// <summary>
    /// The application returned an invalid response when asked to authorize the sidecar.
    /// </summary>
    ProviderInvalidResponse,

    /// <summary>
    /// The application could not be reached when asked to authorize the sidecar.
    /// </summary>
    ProviderUnavailable,

    /// <summary>
    /// The user has not authorized access to the space.
    /// </summary>
    UserNotAuthorized,

    /// <summary>
    /// The application is not authorized to access the space.
    /// </summary>
    AppNotAuthorized,

    /// <summary>
    /// The sidecar is not authorized to access the space.
    /// </summary>
    NotAuthorized,

    /// <summary>
    /// The delegation presented for the space was invalid.
    /// </summary>
    DelegationInvalid,

    /// <summary>
    /// The client attestation presented for the space was invalid.
    /// </summary>
    AttestationInvalid,

    /// <summary>
    /// The space could not be found.
    /// </summary>
    SpaceNotFound,

    /// <summary>
    /// The space has been deleted.
    /// </summary>
    SpaceDeleted,

    /// <summary>
    /// The space authority could not be reached.
    /// </summary>
    AuthorityUnavailable,

    /// <summary>
    /// The space authority refused to issue a credential.
    /// </summary>
    AuthorityRefused,

    /// <summary>
    /// The credential for the space was invalid.
    /// </summary>
    CredentialInvalid,

    /// <summary>
    /// The space authority rejected the credential.
    /// </summary>
    CredentialRejected,

    /// <summary>
    /// The state is not one this library recognizes.
    /// </summary>
    /// <remarks>
    /// <para>The set of states is decided by the sidecar, not by this library, so a state added upstream is surfaced
    /// as <see cref="Unknown"/> rather than causing the response to fail to deserialize.</para>
    /// </remarks>
    Unknown
}
