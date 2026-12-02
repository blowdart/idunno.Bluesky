// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Supplies notification tokens and durably accepts space updates for a <see cref="SpaceNotificationHandler"/>.
/// </summary>
/// <remarks>
/// <para>Implement this in a syncing service that passes a <see cref="SpaceNotificationRegistration"/> to
/// <see cref="AtProtoAgent.AuthorizeSpaceSync"/>. The handler authenticates each callback by comparing the presented
/// token with the value returned from <see cref="GetNotificationToken"/> in constant time.</para>
/// </remarks>
public interface ISpaceNotificationReceiver
{
    /// <summary>Gets the notification token the service registered for a space.</summary>
    /// <param name="space">The space reference named in the callback.</param>
    /// <param name="cancellationToken">A token that can cancel the lookup.</param>
    /// <returns>
    /// The registered token, or <see langword="null"/> if the service does not know the space. Continue returning the token
    /// for a space the service has seen deleted, so a <see cref="SpaceDeletedUpdate"/> notification can still be authenticated.
    /// </returns>
    ValueTask<string?> GetNotificationToken(SpaceAtUri space, CancellationToken cancellationToken);

    /// <summary>Durably records an authenticated space update.</summary>
    /// <param name="space">The space reference the update applies to.</param>
    /// <param name="update">The update, which is a hint to resynchronize rather than verified data.</param>
    /// <param name="cancellationToken">A token that can cancel the operation.</param>
    /// <returns>
    /// <see langword="true"/> once the update has been retained; <see langword="false"/> if it cannot be retained now,
    /// so the authority receives <c>503 Service Unavailable</c> and may retry.
    /// </returns>
    /// <remarks>
    /// <para>Return quickly. Perform synchronization outside the callback, using credentialed sync reads to verify writes
    /// and <see cref="AtProtoAgent.AuthorizeSpaceSync"/> to confirm deletion or renew an expired registration.</para>
    /// </remarks>
    ValueTask<bool> ReceiveUpdate(SpaceAtUri space, SpaceUpdate update, CancellationToken cancellationToken);
}
