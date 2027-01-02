// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// The reasons an application can refuse to authorize a <c>jetstream-spaces</c> sidecar to read a space.
/// </summary>
/// <seealso cref="IJetstreamSpacesAppBackend.Authorize(JetstreamSpacesAuthorizationRequest, CancellationToken)"/>
public enum JetstreamSpacesAuthorizationRefusal
{
    /// <summary>
    /// The space is not in the application's current catalogue.
    /// </summary>
    /// <remarks>
    /// <para>The sidecar can ask about a space shortly after it has been withdrawn from the catalogue, until it next reconciles.</para>
    /// </remarks>
    SpaceNotManaged,

    /// <summary>
    /// The application has no usable grant for the space, other than those the request excludes.
    /// </summary>
    NoEligibleGrant,

    /// <summary>
    /// The application's grants for the space do not cover reading the whole space.
    /// </summary>
    InsufficientScope,

    /// <summary>
    /// A service the application needs, such as the user's personal data server, is unavailable.
    /// </summary>
    Unavailable
}
