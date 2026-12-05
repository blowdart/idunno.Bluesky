// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.Chat;

/// <summary>
/// Creates defensive copies of chat response collections while rejecting null elements.
/// </summary>
internal static class ChatCollection
{
    /// <summary>
    /// Copies the supplied values into a read-only list after validating its elements.
    /// </summary>
    /// <typeparam name="T">The type of the collection elements.</typeparam>
    /// <param name="values">The values to copy.</param>
    /// <returns>A read-only list containing the supplied values.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="values"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="values"/> contains a <see langword="null"/> entry.</exception>
    internal static IReadOnlyList<T> Copy<T>(IEnumerable<T> values) where T : class
    {
        ArgumentNullException.ThrowIfNull(values);
        List<T> copy = [.. values];
        if (copy.Any(value => value is null))
        {
            throw new ArgumentException("Chat collections cannot contain null entries.", nameof(values));
        }

        return copy.AsReadOnly();
    }
}
