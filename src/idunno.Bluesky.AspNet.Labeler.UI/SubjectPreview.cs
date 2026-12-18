// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Labeler.Administration;

namespace idunno.Bluesky.AspNet.Labeler.UI;

/// <summary>Contains untrusted public content for an encoded, locally rendered moderation preview.</summary>
internal sealed record SubjectPreview(
    string Kind,
    string? Url,
    string? DisplayName = null,
    string? Handle = null,
    string? Text = null,
    DateTimeOffset? CreatedAt = null,
    string? Cid = null,
    bool DifferentVersion = false,
    PostPreviewMedia? Media = null,
    string? Error = null,
    bool Verified = false,
    PreviewImage? Avatar = null,
    PreviewImage? Banner = null,
    int? Followers = null,
    int? Following = null,
    int? Posts = null,
    string[]? MediaWarnings = null,
    bool ModerationUnavailable = false,
    bool MatchesReportedVersion = false,
    string[]? MediaLabels = null,
    string? RecordJson = null,
    bool Standalone = false,
    string[]? CurrentLabels = null,
    string[]? AccountLabels = null,
    PostVersionPreview[]? Versions = null,
    string? VersionHistoryError = null)
{
    /// <summary>Gets a value indicating whether distinct revisions should replace the ordinary post preview.</summary>
    internal bool ShowPostHistory => Kind == "Post" && (DifferentVersion || Versions?.Any(version => version.Cid != Cid) == true);

    /// <summary>Resolves the current record's media filters using the moderator's preferences.</summary>
    internal LabelMediaFilter MediaFilters(LabelMediaPreferences preferences)
    {
        LabelMediaFilter filters = LabelMediaFilter.None;
        foreach (string label in MediaLabels ?? [])
        {
            filters |= preferences.ForLabel(label);
        }

        return MediaWarnings is { Length: > 0 } && MediaLabels is not { Length: > 0 } ? LabelMediaFilter.Blur : filters;
    }

    /// <summary>Creates the media container classes matching the requested filters.</summary>
    internal static string MediaClasses(LabelMediaFilter filters) =>
        "media-warning" + (filters != LabelMediaFilter.None ? " media-blurred" : "") +
        (filters.HasFlag(LabelMediaFilter.Blur) ? " media-filter-blur" : "") +
        (filters.HasFlag(LabelMediaFilter.Grayscale) ? " media-filter-grayscale" : "") +
        (filters.HasFlag(LabelMediaFilter.Translucent) ? " media-filter-translucent" : "");
}

/// <summary>Contains bounded post-version details used to compare reported and current content.</summary>
internal sealed record PostVersionPreview(
    string Cid,
    DateTimeOffset IndexedAt,
    DateTimeOffset? EditedAt,
    string? Text,
    bool IsReported,
    string RecordJson,
    PostPreviewMedia? Media = null);

/// <summary>Contains bounded media and an embed availability notice for one particular post revision.</summary>
internal sealed record PostPreviewMedia(
    PreviewImage[] Images,
    bool Gallery,
    string? Notice,
    string? VideoToken,
    string? VideoAlt,
    int? VideoWidth,
    int? VideoHeight);

/// <summary>Contains a bounded raster image fetched by the server, or an explicit unavailable-image explanation.</summary>
internal sealed record PreviewImage(string? DataUrl, string Alt, string? Error = null);
