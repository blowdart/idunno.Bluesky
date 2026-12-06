// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.ObjectModel;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Labeler;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// The labeler service views returned by <c>app.bsky.labeler.getServices</c>, together with any views whose
/// type this version of the SDK does not recognise.
/// </summary>
/// <remarks>
/// <para>The lexicon declares each returned view as an open union, so a service may return a view type added after this
/// SDK was released. The collection itself contains the recognised <see cref="LabelerView"/> and
/// <see cref="LabelerViewDetailed"/> entries, so existing code that enumerates the result is unaffected. Unrecognised
/// entries are kept in <see cref="UnknownViews"/>: each is a <see cref="View"/> whose
/// <see cref="View.ExtensionData"/> holds the original <c>$type</c> and fields, so it can be inspected or serialized
/// back unchanged.</para>
/// <para>The <c>GetLabelerServices</c> APIs return this type through <see cref="ICollection{T}"/> for compatibility; cast the result to
/// <see cref="LabelerViewCollection"/> to read <see cref="UnknownViews"/>.</para>
/// </remarks>
public sealed class LabelerViewCollection : Collection<LabelerView>
{
    /// <summary>
    /// Creates a new instance of <see cref="LabelerViewCollection"/> from the views returned by the service.
    /// </summary>
    /// <param name="labelerViews">The recognised labeler views, in service order.</param>
    /// <param name="unknownViews">The views whose type was not recognised, in service order.</param>
    internal LabelerViewCollection(IList<LabelerView> labelerViews, IReadOnlyList<View> unknownViews) : base(labelerViews)
    {
        UnknownViews = unknownViews;
    }

    /// <summary>
    /// Gets the views returned by the service whose <c>$type</c> is not a labeler view this SDK recognises.
    /// </summary>
    public IReadOnlyList<View> UnknownViews { get; }
}
