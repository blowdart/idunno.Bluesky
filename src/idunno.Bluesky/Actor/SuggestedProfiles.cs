// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace idunno.Bluesky.Actor;

/// <summary>
/// A page of suggested profiles, together with the identifier of the recommendation which produced them.
/// </summary>
/// <param name="collection">A collection of <see cref="ProfileView"/>s to create this instance from.</param>
/// <param name="cursor">An optional cursor for pagination.</param>
/// <param name="recIdStr">An optional snowflake for the recommendation which produced the suggestions.</param>
public sealed class SuggestedProfiles(
    ICollection<ProfileView> collection,
    string? cursor = null,
    string? recIdStr = null) : PagedViewReadOnlyCollection<ProfileView>(collection, cursor)
{
    /// <summary>
    /// Gets the snowflake for the recommendation which produced these suggestions, if the service supplied one.
    /// </summary>
    /// <remarks>
    /// <para>Use this value when submitting recommendation events.</para>
    /// </remarks>
    public string? RecIdStr { get; } = recIdStr;

    /// <summary>
    /// Gets the deprecated integer identifier for the recommendation which produced these suggestions, if the service supplied one.
    /// </summary>
    /// <remarks>
    /// <para><c>app.bsky.actor.getSuggestions</c> marks <c>recId</c> as deprecated; use <see cref="RecIdStr"/> instead.
    /// The value is surfaced so that it is not silently discarded when a service still sends it.</para>
    /// </remarks>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [Obsolete("This property is obsolete. Use RecIdStr instead", false)]
    [SuppressMessage("Info Code Smell", "S1133:Deprecated code should be removed", Justification = "Mirrors a deprecated lexicon field that services may still send.")]
    public long? RecId { get; init; }
}
