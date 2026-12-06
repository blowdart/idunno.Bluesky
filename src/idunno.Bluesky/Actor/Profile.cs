// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.AtProto.Repo;
using idunno.Bluesky.Record;

namespace idunno.Bluesky.Actor;

/// <summary>
/// Encapsulates a Bluesky account profile.
/// </summary>
[SuppressMessage("Naming", "CA1724", Justification = "The System.Web Profile class is part of ASP.NET and has not been carried over to .NET")]
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true,
                 UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(Profile), typeDiscriminator: RecordType.Profile)]
public partial record Profile : BlueskyRecord
{
    private string? _displayName;
    private string? _description;
    private string? _pronouns;
    private IReadOnlyCollection<StrongReference>? _links;

    /// <summary>
    /// Creates a new instance of <see cref="Profile"/>, with the creation date set to the current UTC time.
    /// </summary>
    /// <param name="displayName">The display name of the account, if any.</param>
    /// <param name="description">The description for the account, if any.</param>
    /// <param name="pronouns">The pronouns for the account, if any.</param>
    /// <param name="website">The website for the account, if any.</param>
    /// <param name="avatar">A small image to be displayed next to posts from account, if any.</param>
    /// <param name="banner">A larger horizontal image to display behind profile view, if any.</param>
    /// <param name="pinnedPost">A <see cref="StrongReference"/> to the profile's pinned post, if any.</param>
    /// <param name="labels">Any <see cref="SelfLabels"/> applied to the profile.</param>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "Ease of use")]
    public Profile(
        string? displayName = null,
        string? description = null,
        string? pronouns = null,
        Uri? website = null,
        Blob? avatar = null,
        Blob? banner = null,
        StrongReference? pinnedPost = null,
        SelfLabels? labels = null) : this(
            displayName: displayName,
            description: description,
            pronouns: pronouns,
            website: website,
            avatar: avatar,
            banner: banner,
            joinedViaStarterPack: null,
            pinnedPost: pinnedPost,
            labels: labels,
            createdAt: null)
    {
        CreatedAt = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Creates a new instance of <see cref="Profile"/>.
    /// </summary>
    /// <param name="displayName">The display name of the account, if any.</param>
    /// <param name="description">The description for the account, if any.</param>
    /// <param name="pronouns">The pronouns for the account, if any.</param>
    /// <param name="website">The website for the account, if any.</param>
    /// <param name="avatar">A small image to be displayed next to posts from account, if any.</param>
    /// <param name="banner">A larger horizontal image to display behind profile view, if any.</param>
    /// <param name="pinnedPost">A <see cref="StrongReference"/> to the profile's pinned post, if any.</param>
    /// <param name="labels">Any <see cref="SelfLabels"/> applied to the profile.</param>
    /// <param name="createdAt">The <see cref="DateTimeOffset"/> the record was created at.</param>
    [SuppressMessage("ApiDesign", "RS0027:API with optional parameter(s) should have the most parameters amongst its public overloads", Justification = "Ease of use")]
    public Profile(
        string? displayName,
        string? description,
        string? pronouns,
        Uri? website,
        Blob? avatar,
        Blob? banner,
        StrongReference? pinnedPost,
        SelfLabels? labels,
        DateTimeOffset createdAt) : this(
            displayName: displayName,
            description: description,
            pronouns: pronouns,
            website: website,
            avatar: avatar,
            banner: banner,
            joinedViaStarterPack: null,
            pinnedPost: pinnedPost,
            labels: labels,
            createdAt: createdAt)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="Profile"/>.
    /// </summary>
    /// <param name="displayName">The display name of the account, if any.</param>
    /// <param name="description">The description for the account, if any.</param>
    /// <param name="pronouns">The pronouns for the account, if any.</param>
    /// <param name="website">The website for the account, if any.</param>
    /// <param name="avatar">A small image to be displayed next to posts from account, if any.</param>
    /// <param name="banner">A larger horizontal image to display behind profile view, if any.</param>
    /// <param name="joinedViaStarterPack">A <see cref="StrongReference"/> to the starter pack the account joined through, if any.</param>
    /// <param name="pinnedPost">A <see cref="StrongReference"/> to the profile's pinned post, if any.</param>
    /// <param name="labels">Any <see cref="SelfLabels"/> applied to the profile.</param>
    /// <param name="createdAt">The <see cref="DateTimeOffset"/> the record was created at.</param>
    [JsonConstructor]
    public Profile(
        string? displayName,
        string? description,
        string? pronouns,
        Uri? website,
        Blob? avatar,
        Blob? banner,
        StrongReference? joinedViaStarterPack,
        StrongReference? pinnedPost,
        SelfLabels? labels,
        DateTimeOffset? createdAt)
    {
        DisplayName = displayName;
        Description = description;
        Pronouns = pronouns;
        Website = website;
        Avatar = avatar;
        Banner = banner;
        JoinedViaStarterPack = joinedViaStarterPack;
        PinnedPost = pinnedPost;

        Labels = labels;

        CreatedAt = createdAt;
    }

    /// <summary>
    /// Gets the creation date/time of the profile, if known.
    /// </summary>
    public DateTimeOffset? CreatedAt { get; set; }

    /// <summary>
    /// Gets the display name of the account.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the display name exceeds 640 UTF-8 bytes or 64 graphemes.</exception>
    [JsonInclude]
    public string? DisplayName
    {
        get => _displayName;

        set
        {
            if (value is not null)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetGraphemeLength(), Maximum.DisplayNameLengthInGraphemes);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetUtf8Length(), Maximum.DisplayNameLengthInBytes);
            }

            _displayName = value;
        }
    }

    /// <summary>
    /// Gets the description for the account.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the description exceeds 2560 UTF-8 bytes or 256 graphemes.</exception>
    [JsonInclude]
    public string? Description
    {
        get => _description;

        set
        {
            if (value is not null)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetGraphemeLength(), Maximum.DescriptionLengthInGraphemes);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetUtf8Length(), Maximum.DescriptionLengthInBytes);
            }

            _description = value;
        }
    }

    /// <summary>
    /// Gets the pronouns for the account, if any.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the pronouns exceed 200 UTF-8 bytes or 20 graphemes.</exception>
    [JsonInclude]
    public string? Pronouns
    {
        get => _pronouns;

        set
        {
            if (value is not null)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetGraphemeLength(), Maximum.PronounLengthInGraphemes);
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.GetUtf8Length(), Maximum.PronounLengthInBytes);
            }

            _pronouns = value;
        }
    }

    /// <summary>
    /// Gets the website for the account, if any.
    /// </summary>
    [JsonInclude]
    public Uri? Website { get; set; }

    /// <summary>
    /// Gets a small image to be displayed next to posts from account.
    /// </summary>
    [JsonInclude]
    public Blob? Avatar { get; set; }

    /// <summary>
    /// Gets a larger horizontal image to display behind profile view
    /// </summary>
    [JsonInclude]
    public Blob? Banner { get; set; }

    /// <summary>
    /// If the user joined via a starter pack gets a <see cref="StrongReference"/> to that starter pack.
    /// </summary>
    [JsonInclude]
    public StrongReference? JoinedViaStarterPack { get; init; }

    /// <summary>
    /// Gets a <see cref="StrongReference"/> to the account's pinned post, if any.
    /// </summary>
    [JsonInclude]
    public StrongReference? PinnedPost { get; set; }

    /// <summary>
    /// Gets or sets the profile's links, in display order.
    /// </summary>
    /// <exception cref="ArgumentNullException">An entry is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">More than ten links are specified.</exception>
    [JsonIgnore]
    public IReadOnlyCollection<StrongReference>? Links
    {
        get => _links;
        set
        {
            if (value is not null)
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Count, 10);
                foreach (StrongReference link in value)
                {
                    ArgumentNullException.ThrowIfNull(link);
                }
            }

            _links = value is null ? null : Array.AsReadOnly(value.ToArray());
        }
    }

    [JsonInclude]
    [JsonPropertyName("links")]
    internal IReadOnlyCollection<StrongReference>? SerializedLinks
    {
        get => Links;
        set
        {
            try
            {
                Links = value;
            }
            catch (ArgumentException exception)
            {
                throw new JsonException("Profile links must contain at most ten non-null references.", exception);
            }
        }
    }

    /// <summary>
    /// Gets any <see cref="SelfLabels"/> applied to the profile.
    /// </summary>
    /// <remarks>
    /// <para>Profile self labels can only be one or more of the known <see href="https://docs.bsky.app/docs/advanced-guides/moderation#global-label-values">global values</see>.</para>
    /// <para>The value is <see langword="null"/> when the profile has no <c>labels</c> property, so a profile without labels
    /// round-trips without gaining an empty labels object. Setting <see cref="Bot"/> or <see cref="DiscourageShowingToLoggedOutUsers"/>
    /// to <see langword="true"/> creates the label collection when it is absent.</para>
    /// </remarks>
    [JsonInclude]
    [SuppressMessage("Major Code Smell", "S2292:Trivial properties should be auto-implemented", Justification = "The backing field is created on demand by the Bot and DiscourageShowingToLoggedOutUsers setters, which cannot assign an init-only property.")]
    public SelfLabels? Labels
    {
        get => _labels;
        init => _labels = value;
    }

    /// <summary>
    /// Backing store for <see cref="Labels"/>. It is a mutable field so the <see cref="Bot"/> and
    /// <see cref="DiscourageShowingToLoggedOutUsers"/> setters can create the collection on first use while
    /// <see cref="Labels"/> itself stays init-only.
    /// </summary>
    private SelfLabels? _labels;

    /// <summary>
    /// Gets or sets a flag indicating whether applications should be discouraged from showing this profile and this
    /// profile's posts to unauthenticated users.
    /// </summary>
    [JsonIgnore]
    public bool DiscourageShowingToLoggedOutUsers
    {
        get
        {
            return _labels is not null && _labels.Contains(SelfLabelValues.DiscourageShowingToLoggedOutUser);
        }

        set
        {
            if (value)
            {
                _labels ??= new SelfLabels();
                _labels.AddLabel(SelfLabelValues.DiscourageShowingToLoggedOutUser);
            }
            else
            {
                _labels?.RemoveLabel(SelfLabelValues.DiscourageShowingToLoggedOutUser);
            }
        }
    }

    /// <summary>
    /// Gets or sets a flag indicating whether this profile self identifies as a bot.
    /// </summary>
    [JsonIgnore]
    public bool Bot
    {
        get
        {
            return _labels is not null && _labels.Contains(SelfLabelValues.Bot);
        }

        set
        {
            if (value)
            {
                _labels ??= new SelfLabels();
                _labels.AddLabel(SelfLabelValues.Bot);
            }
            else
            {
                _labels?.RemoveLabel(SelfLabelValues.Bot);
            }
        }
    }
}