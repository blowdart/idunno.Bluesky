// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Labeler.Model;

/// <summary>
/// The response from <c>app.bsky.labeler.getServices</c>.
/// </summary>
/// <remarks>
/// <para>The lexicon declares each entry in <c>views</c> as an open union of <c>app.bsky.labeler.defs#labelerView</c> and
/// <c>app.bsky.labeler.defs#labelerViewDetailed</c>. Entries are typed as the open-union base <see cref="View"/> so that a
/// variant this SDK does not know is retained, with its <c>$type</c> and fields in <see cref="View.ExtensionData"/>, rather
/// than failing the whole response. Because the entries are union members each one must carry <c>$type</c>; the AppView
/// always writes it. <see cref="BlueskyServer.GetLabelerServices"/> splits the known and unknown entries.</para>
/// </remarks>
internal sealed record GetServicesResponse
{
    /// <summary>
    /// Gets the labeler service views, in the order the service returned them.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public IReadOnlyList<View> Views { get; set; } = [];
}
