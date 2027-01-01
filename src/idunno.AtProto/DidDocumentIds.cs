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

    /// <summary>
    /// Gets the single entry in <paramref name="entries"/> whose identifier matches <paramref name="fragment"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Because both identifier forms are accepted, a document can identify the same fragment twice, for example as
    ///   <c>#atproto_pds</c> and <c>did#atproto_pds</c>. Choosing one would depend on the order of the entries, so a duplicate,
    ///   even one whose values agree, is treated as ambiguous and nothing is returned.
    /// </para>
    /// </remarks>
    /// <typeparam name="T">The type of entry.</typeparam>
    /// <param name="entries">The verification methods or services to search. <see langword="null"/> entries, which a deserialized document may contain, are ignored.</param>
    /// <param name="getId">Gets the identifier of an entry.</param>
    /// <param name="did">The <see cref="Did"/> of the document containing the entries.</param>
    /// <param name="fragment">The fragment, without a leading <c>#</c>, to match.</param>
    /// <returns>The matching entry, or <see langword="null"/> if no entry or more than one entry matches.</returns>
    internal static T? FindSingle<T>(IEnumerable<T>? entries, Func<T, string?> getId, Did did, string fragment) where T : class
    {
        if (entries is null)
        {
            return null;
        }

        T[] matches = [.. entries.Where(entry => entry is not null && Matches(getId(entry), did, fragment)).Take(2)];
        return matches is [T match] ? match : null;
    }
}
