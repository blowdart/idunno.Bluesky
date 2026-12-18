// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Embed;

/// <summary>
/// Defines the record structure for embedding videos in a post.
/// </summary>
public record EmbeddedVideo : EmbeddedMediaBase, IValidatableObject, IRecordValidatable
{
    /// <summary>
    /// Constructs a new instance of <see cref="EmbeddedVideo"/>
    /// </summary>
    /// <param name="video">The <see cref="Blob"/> containing the video.</param>
    /// <param name="captions">A collection of <see cref="Caption"/>s for the video, if any.</param>
    /// <param name="altText">The alternative text for the video, if any.</param>
    /// <param name="aspectRatio">The <see cref="AspectRatio"/> of the video, if any.</param>
    /// <param name="presentation">A hint to the client about how to present the video.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="video"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public EmbeddedVideo(
        Blob video,
        ICollection<Caption>? captions = null,
        string? altText = null,
        AspectRatio? aspectRatio = null,
        string? presentation = null)
    {
        ArgumentNullException.ThrowIfNull(video);

        Video = video;
        Captions = captions;
        AltText = altText;
        AspectRatio = aspectRatio;
        Presentation = presentation;
    }

    /// <summary>
    /// Constructs a new instance of <see cref="EmbeddedVideo"/>
    /// </summary>
    /// <param name="video">The <see cref="Blob"/> containing the video.</param>
    /// <param name="captions">A collection of <see cref="Caption"/>s for the video, if any.</param>
    /// <param name="altText">The alternative text for the video, if any.</param>
    /// <param name="aspectRatio">The <see cref="AspectRatio"/> of the video, if any.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="video"/> is <see langword="null"/>.</exception>
    // 1.4.0 BACKCOMPAT OVERLOAD -- DO NOT TOUCH
    public EmbeddedVideo(
        Blob video,
        ICollection<Caption>? captions,
        string? altText,
        AspectRatio? aspectRatio) : this(video, captions, altText, aspectRatio, presentation: null)
    {
        ArgumentNullException.ThrowIfNull(video);
    }

    /// <summary>
    /// Constructs a new instance of <see cref="EmbeddedVideo"/>
    /// </summary>
    /// <param name="video">The <see cref="Blob"/> containing the video.</param>
    /// <param name="caption">A <see cref="Caption"/> for the video, if any.</param>
    /// <param name="altText">The alternative text for the video, if any.</param>
    /// <param name="aspectRatio">The <see cref="AspectRatio"/> of the video, if any.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="video"/> or <paramref name="caption"/> is <see langword="null"/>.</exception>
    // 1.4.0 BACKCOMPAT OVERLOAD -- DO NOT TOUCH
    public EmbeddedVideo(
        Blob video,
        Caption caption,
        string? altText,
        AspectRatio? aspectRatio) : this(video, [caption], altText, aspectRatio, presentation: null)
    {
        ArgumentNullException.ThrowIfNull(video);
        ArgumentNullException.ThrowIfNull(caption);
    }

    /// <summary>
    /// Gets the <see cref="Blob"/> information for the video.
    /// </summary>
    [JsonInclude]
    public Blob Video { get; init; }

    /// <summary>
    /// Gets a collection of <see cref="Caption"/>s for the video, if any.
    /// </summary>
    [JsonInclude]
    public ICollection<Caption>? Captions
    {
        get;
        init => field = value is null ? null : [.. value];
    }

    /// <summary>
    /// Gets or sets the alternative text for the video, if any.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("alt")]
    public string? AltText { get; set; }

    /// <summary>
    /// Gets the <see cref="AspectRatio"/> of the video, if any.
    /// </summary>
    [JsonInclude]
    public AspectRatio? AspectRatio { get; init; }

    /// <summary>
    /// Gets a hint to the client about how to present the video.
    /// Known values are provided by <see cref="VideoPresentationKnownValues"/>, but may contain any value.
    /// </summary>
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Presentation { get; init; }

    /// <summary>
    /// Validates the video blob, captions and aspect ratio.
    /// </summary>
    /// <param name="validationContext">The context in which the validation is performed.</param>
    /// <returns>A collection of validation errors, or an empty collection when the video is valid.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="validationContext"/> is <see langword="null"/>.</exception>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        return ValidateVideo();
    }

    IEnumerable<ValidationResult> IRecordValidatable.ValidateRecord() => ValidateVideo();

    private IEnumerable<ValidationResult> ValidateVideo()
    {
        foreach (ValidationResult result in RecordValidation.Blob(Video, nameof(Video), 300_000_000, "video/mp4"))
        {
            yield return result;
        }

        foreach (ValidationResult result in RecordValidation.Nested(AspectRatio, nameof(AspectRatio), required: false))
        {
            yield return result;
        }

        if (Captions is not null)
        {
            if (Captions.Count > Maximum.EmbedVideoCaptions)
            {
                yield return new ValidationResult(
                    $"A video cannot contain more than {Maximum.EmbedVideoCaptions} captions.",
                    [nameof(Captions)]);
            }

            int index = 0;
            foreach (Caption? caption in Captions)
            {
                foreach (ValidationResult result in RecordValidation.Nested(caption, $"{nameof(Captions)}[{index}]"))
                {
                    yield return result;
                }

                index++;
            }
        }
    }

    /// <summary>
    /// Determines whether the specified <see cref="EmbeddedVideo"/> is equal to the current instance.
    /// </summary>
    /// <param name="other">The <see cref="EmbeddedVideo"/> to compare against the current instance.</param>
    /// <returns><see langword="true" /> if <paramref name="other"/> is equal to the current instance, otherwise <see langword="false" />.</returns>
    /// <remarks>
    /// <para><see cref="Captions"/> is compared by its contents rather than by reference.</para>
    /// </remarks>
    public virtual bool Equals(EmbeddedVideo? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || EqualityContract != other.EqualityContract)
        {
            return false;
        }

        return base.Equals(other) &&
            Video == other.Video &&
            AltText == other.AltText &&
            AspectRatio == other.AspectRatio &&
            Presentation == other.Presentation &&
            CollectionComparison.SequenceEquals(Captions, other.Captions);
    }

    /// <summary>
    /// Returns the hash code for the current instance.
    /// </summary>
    /// <returns>The hash code for the current instance.</returns>
    public override int GetHashCode()
    {
        HashCode hashCode = new();

        hashCode.Add(base.GetHashCode());
        hashCode.Add(Video);
        hashCode.Add(AltText);
        hashCode.Add(AspectRatio);
        hashCode.Add(Presentation);
        CollectionComparison.AddSequence(ref hashCode, Captions);

        return hashCode.ToHashCode();
    }
}

/// <summary>
/// Known values for the <see cref="EmbeddedVideo.Presentation"/> property.
/// </summary>
public static class VideoPresentationKnownValues
{
    /// <summary>
    /// The default presentation hint for an embedded video.
    /// </summary>
    public static string Default => "default";

    /// <summary>
    /// Hint to the client the presentation should like a GIF.
    /// </summary>
    public static string Gif => "gif";
}

/// <summary>
/// Holds caption information for a video.
/// </summary>
/// <remarks>
/// <para>Captions are in the <see href="https://www.w3.org/TR/webvtt1/">VTT</see> format.</para>
/// </remarks>
public record Caption : IValidatableObject, IRecordValidatable
{
    internal Caption(string lang, Blob file, bool validate)
    {
        if (validate)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(lang);
        }

        ArgumentNullException.ThrowIfNull(file);
        Lang = lang;
        File = file;
    }

    /// <summary>
    /// Creates a new instance of <see cref="Caption"/>.
    /// </summary>
    /// <param name="lang">The language for the caption file.</param>
    /// <param name="file">The blob containing the caption file.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="lang"/> is <see langword="null" /> or whitespace.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="file"/> is <see langword="null" />.</exception>
    [JsonConstructor]
    public Caption(string lang, Blob file) : this(lang, file, validate: true)
    {
    }

    /// <summary>
    /// Gets the language for the caption file.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public string Lang { get; init; }

    /// <summary>
    /// Gets the blob containing the caption file.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public Blob File { get; init; }

    /// <summary>
    /// Validates the caption language and blob.
    /// </summary>
    /// <param name="validationContext">The context in which the validation is performed.</param>
    /// <returns>A collection of validation errors, or an empty collection when the caption is valid.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="validationContext"/> is <see langword="null"/>.</exception>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        ArgumentNullException.ThrowIfNull(validationContext);

        return ValidateCaption();
    }

    IEnumerable<ValidationResult> IRecordValidatable.ValidateRecord() => ValidateCaption();

    private IEnumerable<ValidationResult> ValidateCaption()
    {
        if (string.IsNullOrWhiteSpace(Lang))
        {
            yield return new ValidationResult("A caption language is required.", [nameof(Lang)]);
        }

        foreach (ValidationResult result in RecordValidation.Blob(File, nameof(File), 20_000, "text/vtt"))
        {
            yield return result;
        }
    }
}