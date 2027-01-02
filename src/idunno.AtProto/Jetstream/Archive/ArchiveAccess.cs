// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Jetstream.Archive;

/// <summary>
/// Identifies which archive API a request is sent to, and the credential it is sent with.
/// </summary>
/// <param name="ApiKey">The raw API key for the public archive. Never sent to a Spaces sidecar.</param>
/// <param name="Spaces">
///   <see langword="true"/> to use the <c>network.bsky.jetstream.spaces</c> endpoints a Spaces sidecar serves,
///   which have no API key.
/// </param>
internal readonly record struct ArchiveAccess(string? ApiKey, bool Spaces)
{
    /// <summary>
    /// Gets the lexicon namespace of the archive endpoints.
    /// </summary>
    internal string Namespace => Spaces ? "network.bsky.jetstream.spaces" : "network.bsky.jetstream";

    /// <summary>
    /// Checks a public archive API key is present.
    /// </summary>
    /// <param name="apiKey">The API key.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="apiKey"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="apiKey"/> is empty or white space.</exception>
    internal static void ValidateApiKey(string? apiKey) => ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

    /// <summary>
    /// Returns a <see cref="string"/> describing the access without revealing the API key.
    /// </summary>
    /// <returns>A description of the access.</returns>
    public override string ToString() => Spaces ? "Spaces" : "ApiKey = [redacted]";
}
