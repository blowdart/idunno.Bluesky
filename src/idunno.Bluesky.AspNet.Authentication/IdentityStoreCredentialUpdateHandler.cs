// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto.Events;

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Creates revision-aware callbacks that persist credential updates to one sign-in record.
/// </summary>
internal static class IdentityStoreCredentialUpdateHandler
{
    /// <summary>
    /// Creates a callback which serializes updates and advances its expected revision after each successful write.
    /// </summary>
    /// <param name="store">The identity store to update.</param>
    /// <param name="identity">The identity carrying the record key and current revision.</param>
    /// <param name="timeProvider">The clock used for OAuth expiry fallbacks.</param>
    /// <returns>A callback for an agent's credential updates.</returns>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The callback retains the gate for its lifetime, and the callback contract has no disposal hook.")]
    internal static Func<CredentialsUpdatedEventArgs, CancellationToken, Task> Create(
        IIdentityStore store,
        System.Security.Claims.ClaimsIdentity identity,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(timeProvider);

        Guid recordKey = IdentityStoreClaims.GetRecordKey(identity);
        long revision = IdentityStoreClaims.GetRevision(identity);
        SemaphoreSlim gate = new(1, 1);

        return async (e, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(e);

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (await store.TryUpdateCredentials(
                    recordKey,
                    revision,
                    e.AccessCredentials,
                    timeProvider.GetUtcNow().AddHours(1),
                    cancellationToken).ConfigureAwait(false))
                {
                    revision++;
                }
            }
            finally
            {
                gate.Release();
            }
        };
    }
}
