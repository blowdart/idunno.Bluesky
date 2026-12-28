// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.Labeler.Host;

/// <summary>Initializes the external database backing canonical website authentication and Data Protection.</summary>
public interface ILabelerHostAuthenticationPersistence
{
    /// <summary>Initializes or validates durable identity, correlation and append-only key storage before serving.</summary>
    /// <param name="cancellationToken">The cancellation token for initialization.</param>
    /// <returns>A task representing initialization.</returns>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Deletes unencrypted Data Protection keys and invalidates persisted website sign-ins that depend on the old key ring.</summary>
    /// <param name="cancellationToken">The cancellation token for deletion.</param>
    /// <returns>The number of unencrypted Data Protection keys deleted.</returns>
    /// <remarks><para>When one or more unencrypted keys are deleted, all persisted identities, login state and refresh locks are also removed.
    /// Users must sign in again. Encrypted keys and revocation records are retained.</para></remarks>
    Task<int> DeleteUnencryptedKeysAsync(CancellationToken cancellationToken);
}
