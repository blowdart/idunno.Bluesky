// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// The errors a <c>jetstream-spaces</c> sidecar and an application can return to each other over the control connection.
/// </summary>
/// <remarks>
/// <para>Success is represented by <see langword="null"/>, not by any member of this enumeration.</para>
/// </remarks>
public enum JetstreamSpacesAppError
{
    /// <summary>
    /// The parameters or catalogue cursor are invalid.
    /// </summary>
    InvalidRequest,

    /// <summary>
    /// The receiver does not implement the method.
    /// </summary>
    MethodNotFound,

    /// <summary>
    /// An internal operation failed. Details remain with the receiver.
    /// </summary>
    InternalServerError,

    /// <summary>
    /// The connection, its capacity, or a service the receiver needs is unavailable.
    /// </summary>
    /// <remarks>
    /// <para>This is the only error worth retrying. See <see cref="JetstreamSpacesAppClient.NotifySpaceAvailable(SpaceAtUri, CancellationToken)"/>.</para>
    /// </remarks>
    Unavailable,

    /// <summary>
    /// The space is not in the application's catalogue.
    /// </summary>
    SpaceNotManaged,

    /// <summary>
    /// No usable grant, which has not been excluded, is available.
    /// </summary>
    NoEligibleGrant,

    /// <summary>
    /// The candidate grants do not cover reading the whole space.
    /// </summary>
    InsufficientScope
}
