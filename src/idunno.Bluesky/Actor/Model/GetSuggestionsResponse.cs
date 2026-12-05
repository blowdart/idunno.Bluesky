// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Actor.Model;

[SuppressMessage("Performance", "CA1812", Justification = "Used in GetSuggestions.")]
internal sealed record GetSuggestionsResponse
{
    [JsonConstructor]
    public GetSuggestionsResponse(string? cursor, IReadOnlyCollection<ProfileView> actors, long? recId, string? recIdStr)
    {
        Cursor = cursor;
        Actors = actors;
        RecId = recId;
        RecIdStr = recIdStr;
    }

    [JsonInclude]
    public string? Cursor { get; init; }

    [JsonInclude]
    [JsonRequired]
    public IReadOnlyCollection<ProfileView> Actors { get; init; }

    /// <summary>
    /// Gets the deprecated integer recommendation identifier, if the service supplied it.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon marks <c>recId</c> as deprecated in favour of <c>recIdStr</c>, but services may still send it,
    /// so it is read rather than discarded.</para>
    /// </remarks>
    [JsonInclude]
    public long? RecId { get; init; }

    [JsonInclude]
    public string? RecIdStr { get; init; }
}