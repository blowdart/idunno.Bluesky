// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Graph;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Encapsulates a basic view over a list.
/// </summary>
/// <remarks><para>See https://github.com/bluesky-social/atproto/blob/main/lexicons/app/bsky/graph/defs.json</para></remarks>
[DebuggerDisplay("{DebuggerDisplay,nq}")]
public record ListViewBasic : View
{
    /// <summary>
    /// Creates a new instance of <see cref="ListViewBasic"/>
    /// </summary>
    /// <param name="uri">The <see cref="AtUri"/> of the list.</param>
    /// <param name="cid">The <see cref="Cid">content identifier</see> of the list.</param>
    /// <param name="name">The name of the list.</param>
    /// <param name="purpose">The list's purpose.</param>
    /// <param name="avatar">A <see cref="Uri"/> to the list's avatar, if any.</param>
    /// <param name="listItemCount">The number of items in the list.</param>
    /// <param name="labels">Labels applied to the list</param>
    /// <param name="viewer">A view of the relationship between the view and the current user.</param>
    /// <param name="indexedAt">The date and time the list was last indexed at.</param>
    /// <exception cref="ArgumentNullException">Throws if <paramref name="uri"/>, <paramref name="cid"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="System.Text.Json.JsonException">The purpose is not recognized. Set <see cref="PurposeValue"/> to retain a service-defined value.</exception>
    /// <remarks>
    /// <para>The <paramref name="name"/> is not validated against the length limits the lexicon places on
    /// <see cref="List.Name"/>. A view is a projection of whatever the service returned, so validating it here would
    /// turn an unexpected value from the service into an exception which fails the whole response rather than the
    /// single list it came from. Limits are enforced on <see cref="List"/>, the record which is actually written.</para>
    /// </remarks>
    public ListViewBasic(
        AtUri uri,
        Cid cid,
        string name,
        ListPurpose purpose,
        Uri? avatar,
        int? listItemCount,
        IReadOnlyCollection<Label>? labels,
        ListViewerState? viewer,
        DateTimeOffset? indexedAt) : this(uri, cid, name, purpose, null, avatar, listItemCount, labels, viewer, indexedAt)
    {
    }

    [JsonConstructor]
    internal ListViewBasic(
        AtUri uri,
        Cid cid,
        string name,
        ListPurpose purpose,
        string? purposeValue,
        Uri? avatar,
        int? listItemCount,
        IReadOnlyCollection<Label>? labels,
        ListViewerState? viewer,
        DateTimeOffset? indexedAt)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(cid);
        ArgumentNullException.ThrowIfNull(name);

        Uri = uri;
        Cid = cid;

        Name = name;
        PurposeValue = purposeValue ?? ListPurposeConverter.ToWireValue(purpose);
        Avatar = avatar;

        ListItemCount = listItemCount;

        if (labels is null)
        {
            Labels = new List<Label>().AsReadOnly();
        }
        else
        {
            Labels = new List<Label>(labels).AsReadOnly();
        }

        Viewer = viewer;
        IndexedAt = indexedAt;
    }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the record.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public AtUri Uri { get; init; }

    /// <summary>
    /// Gets the <see cref="AtProto.Cid">Content Identifier</see> of the record.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public Cid Cid { get; init; }

    /// <summary>
    /// Gets a <see cref="StrongReference"/> for the record.
    /// </summary>
    [JsonIgnore]
    public StrongReference StrongReference => new(Uri, Cid);

    /// <summary>
    /// Gets the name of the list.
    /// </summary>
    [JsonRequired]
    public string Name { get; init; }

    /// <summary>
    /// Gets the list's purpose.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value is not recognized. Set <see cref="PurposeValue"/> to retain a service-defined value.</exception>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters.
    [JsonPropertyName("purposeProjection")]
    public ListPurpose Purpose
    {
        get => ListPurposeConverter.FromWireValue(PurposeValue);
        init => PurposeValue = ListPurposeConverter.ToWireValue(value);
    }

    /// <summary>
    /// Gets the service-defined list purpose, retaining unrecognized values.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("purpose")]
    public string PurposeValue
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }

    /// <summary>
    /// A <see cref="Uri"/> to the list's avatar, if any.
    /// </summary>
    public Uri? Avatar { get; init; }

    /// <summary>
    /// The number of items in the list, or <see langword="null"/> when the service did not report it.
    /// </summary>
    /// <remarks>
    /// <para>The Lexicon makes <c>listItemCount</c> optional. An omitted count is kept as <see langword="null"/> rather than
    /// being replaced with zero, so re-serializing a view does not invent a count the service never sent.</para>
    /// </remarks>
    public int? ListItemCount { get; init; }

    /// <summary>
    /// Labels applied to the list by the user's list subscriptions.
    /// </summary>
    [NotNull]
    public IReadOnlyCollection<Label> Labels { get; init; }

    /// <summary>
    /// Gets a view of the relationship between the view and the current user.
    /// </summary>
    public ListViewerState? Viewer { get; init; }

    /// <summary>
    /// The date and time the list was last indexed at.
    /// </summary>
    public DateTimeOffset? IndexedAt { get; init; }

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private string DebuggerDisplay
    {
        get
        {
            return $"{{{Name} ({Uri})}}";
        }
    }
}