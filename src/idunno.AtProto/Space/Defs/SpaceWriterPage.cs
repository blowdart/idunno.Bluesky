// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Contains recognized writer updates and their original response entries.</summary>
/// <remarks>
/// <para>The typed collection excludes entries this SDK does not recognize. <see cref="RawUpdates"/> preserves every
/// entry in its original order, including unknown variants. The listing is not authenticated and must not be used
/// as proof of writer identity, completeness or freshness.</para>
/// </remarks>
public sealed class SpaceWriterPage : PagedReadOnlyCollection<SpaceWriterUpdate>
{
    /// <summary>Initializes a page from its recognized and original updates.</summary>
    /// <param name="updates">The recognized updates.</param>
    /// <param name="rawUpdates">The original update entries.</param>
    /// <param name="cursor">The optional pagination cursor.</param>
    internal SpaceWriterPage(List<SpaceWriterUpdate> updates, List<JsonElement> rawUpdates, string? cursor)
        : base(updates, cursor)
    {
        RawUpdates = rawUpdates.AsReadOnly();
        HasUnknownUpdates = rawUpdates.Count != updates.Count;
    }

    /// <summary>Gets the original untrusted update entries in response order, including unknown variants.</summary>
    public IReadOnlyList<JsonElement> RawUpdates { get; }

    /// <summary>Gets a value that indicates whether the page contains entries omitted from the typed collection.</summary>
    public bool HasUnknownUpdates { get; }
}
