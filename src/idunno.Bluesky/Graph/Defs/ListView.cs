// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Actor;
using idunno.Bluesky.RichText;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Graph;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Encapsulates a view over a list.
/// </summary>
/// <remarks>
/// <para>The Lexicon (<c>app.bsky.graph.defs#listView</c>) requires <c>indexedAt</c>, whereas <c>#listViewBasic</c> makes it optional.
/// Because <see cref="ListView"/> inherits the optional property from <see cref="ListViewBasic"/>, the requirement is enforced
/// after deserialization by <see cref="IJsonOnDeserialized.OnDeserialized"/> rather than with <see cref="JsonRequiredAttribute"/>.</para>
/// </remarks>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public sealed record ListView : ListViewBasic, IJsonOnDeserialized
{
    /// <summary>
    /// Creates a new instance of <see cref="ListViewBasic"/>
    /// </summary>
    /// <param name="uri">The <see cref="AtUri"/> of the list.</param>
    /// <param name="cid">The <see cref="Cid">content identifier</see> of the list.</param>
    /// <param name="creator">A <see cref="ProfileView"/> of the list creator.</param>
    /// <param name="name">The name of the list.</param>
    /// <param name="purpose">The list's purpose.</param>
    /// <param name="description">The description of the list.</param>
    /// <param name="descriptionFacets">Any <see cref="Facet"/>s applied to the <paramref name="description"/>.</param>
    /// <param name="avatar">A <see cref="Uri"/> to the list's avatar, if any.</param>
    /// <param name="listItemCount">The number of items in the list.</param>
    /// <param name="labels">Labels applied to the list</param>
    /// <param name="viewer">A view of the relationship between the view and the current user.</param>
    /// <param name="indexedAt">The date and time the list was last indexed at.</param>
    /// <exception cref="ArgumentNullException">The list address, content identifier or name is <see langword="null"/>.</exception>
    /// <exception cref="System.Text.Json.JsonException">The purpose is not recognized. Set <see cref="ListViewBasic.PurposeValue"/> to retain a service-defined value.</exception>
    public ListView(
        AtUri uri,
        Cid cid,
        ProfileView creator,
        string name,
        ListPurpose purpose,
        string? description,
        IReadOnlyCollection<Facet>? descriptionFacets,
        Uri? avatar,
        int? listItemCount,
        IReadOnlyCollection<Label>? labels,
        ListViewerState? viewer,
        DateTimeOffset? indexedAt) : this(uri, cid, creator, name, purpose, null, description, descriptionFacets, avatar, listItemCount, labels, viewer, indexedAt)
    {
    }

    [JsonConstructor]
    internal ListView(
        AtUri uri,
        Cid cid,
        ProfileView creator,
        string name,
        ListPurpose purpose,
        string? purposeValue,
        string? description,
        IReadOnlyCollection<Facet>? descriptionFacets,
        Uri? avatar,
        int? listItemCount,
        IReadOnlyCollection<Label>? labels,
        ListViewerState? viewer,
        DateTimeOffset? indexedAt) : base(uri, cid, name, purpose, purposeValue, avatar, listItemCount, labels, viewer, indexedAt)
    {
        Creator = creator;
        Description = description;
        DescriptionFacets = descriptionFacets;
    }

    /// <summary>
    /// Gets a <see cref="ProfileView"/> of the list creator.
    /// </summary>
    [JsonRequired]
    public ProfileView Creator { get; init; }

    /// <summary>
    /// Gets the description of the list.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets any <see cref="Facet" />s applied to the <see cref="Description"/>.
    /// </summary>
    public IReadOnlyCollection<Facet>? DescriptionFacets { get; init; }

    /// <summary>
    /// Rejects a deserialized list view that omits the Lexicon-required <c>indexedAt</c> property.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">Thrown when <see cref="ListViewBasic.IndexedAt"/> was not present in the JSON.</exception>
    void IJsonOnDeserialized.OnDeserialized()
    {
        if (IndexedAt is null)
        {
            throw new System.Text.Json.JsonException("JSON deserialization for type 'idunno.Bluesky.Graph.ListView' was missing required properties including: 'indexedAt'.");
        }
    }

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private string DebuggerDisplay
    {
        get
        {
            if (!string.IsNullOrEmpty(Description))
            {
                return '{' + $"{Name} : {Description} ({Uri})" + "}";
            }
            else
            {
                return '{' + $"{Name} ({Uri})" + "}";
            }
        }
    }
}