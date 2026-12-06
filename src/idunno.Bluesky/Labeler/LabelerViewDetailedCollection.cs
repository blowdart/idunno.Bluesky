// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.ObjectModel;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Labeler;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// The detailed labeler service views returned by <c>GetUserSubscribedLabelerServices</c>, together with unrecognized views.
/// </summary>
/// <remarks>
/// <para>The collection contains recognized <see cref="LabelerViewDetailed"/> entries. Unrecognized future variants are
/// retained in <see cref="UnknownViews"/> as <see cref="View"/> instances whose <see cref="View.ExtensionData"/> contains
/// their original <c>$type</c> and fields. Recognized <see cref="LabelerView"/> entries without detailed policies are not
/// included.</para>
/// <para>The API returns this type through <see cref="ICollection{T}"/> for compatibility; cast the result to
/// <see cref="LabelerViewDetailedCollection"/> to read <see cref="UnknownViews"/>.</para>
/// </remarks>
public sealed class LabelerViewDetailedCollection : Collection<LabelerViewDetailed>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="LabelerViewDetailedCollection"/> class.
    /// </summary>
    /// <param name="labelerViews">The recognized detailed labeler views, in service order.</param>
    /// <param name="unknownViews">The unrecognized views, in service order.</param>
    internal LabelerViewDetailedCollection(IList<LabelerViewDetailed> labelerViews, IReadOnlyList<View> unknownViews) : base(labelerViews)
    {
        UnknownViews = unknownViews;
    }

    /// <summary>
    /// Gets the service views whose <c>$type</c> this SDK does not recognize.
    /// </summary>
    public IReadOnlyList<View> UnknownViews { get; }
}
