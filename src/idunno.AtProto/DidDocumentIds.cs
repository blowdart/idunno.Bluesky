// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto;

/// <summary>
/// Matches the identifiers of verification methods and services in a <see cref="DidDocument"/>.
/// </summary>
/// <remarks>
/// <para>
///   A DID document may identify an entry relative to the document, as <c>#fragment</c>, or absolutely, as <c>did#fragment</c>.
///   <c>plc.directory</c> currently publishes absolute verification method identifiers and relative service identifiers, but other
///   directories, including the reference development PLC server, may use either form. Both forms are accepted, matching the reference
///   implementation's <c>findItemById</c>. An absolute identifier only matches when its DID is the document's own DID.
/// </para>
/// </remarks>
internal static class DidDocumentIds
{
    /// <summary>
    /// Determines whether <paramref name="id"/> identifies the entry named <paramref name="fragment"/> in the document for <paramref name="did"/>.
    /// </summary>
    /// <param name="id">The identifier of a verification method or service.</param>
    /// <param name="did">The <see cref="Did"/> of the document containing the entry.</param>
    /// <param name="fragment">The fragment, without a leading <c>#</c>, to match.</param>
    /// <returns><see langword="true"/> if <paramref name="id"/> is <c>#fragment</c> or <c>did#fragment</c>; otherwise <see langword="false"/>.</returns>
    internal static bool Matches(string? id, Did did, string fragment)
    {
        if (id is null)
        {
            return false;
        }

        if (id.StartsWith('#'))
        {
            return id.Length == fragment.Length + 1 &&
                id.AsSpan(1).SequenceEqual(fragment);
        }

        string didValue = did.Value;
        return id.Length == didValue.Length + 1 + fragment.Length &&
            id.StartsWith(didValue, StringComparison.Ordinal) &&
            id[didValue.Length] == '#' &&
            id.EndsWith(fragment, StringComparison.Ordinal);
    }
}
