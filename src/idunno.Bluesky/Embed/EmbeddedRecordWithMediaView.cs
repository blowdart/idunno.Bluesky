// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed;

/// <summary>
/// An embedded record with media.
/// </summary>
public sealed record EmbeddedRecordWithMediaView : EmbeddedRecordView
{
    private EmbeddedView? _media;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedRecordWithMediaView"/> class.
    /// </summary>
    /// <remarks>
    /// <para>Set <see cref="Record"/> and <see cref="Media"/> before using the instance. The parameterless
    /// constructor allows source-generated JSON contracts to restore shared references before populating it.</para>
    /// </remarks>
    [JsonConstructor]
    public EmbeddedRecordWithMediaView()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedRecordWithMediaView"/> class.
    /// </summary>
    /// <param name="record">The embedded record view.</param>
    /// <param name="media">The embedded media view.</param>
    /// <exception cref="ArgumentNullException"><paramref name="record"/> or <paramref name="media"/> is <see langword="null"/>.</exception>
    // The cast selects the value constructor instead of the synthesized EmbeddedRecordView copy constructor.
    public EmbeddedRecordWithMediaView(EmbeddedRecordView record, EmbeddedView media) : base((idunno.Bluesky.View)record)
    {
        ArgumentNullException.ThrowIfNull(media);

        Media = media;
    }

    /// <summary>
    /// Gets or sets the embedded record view.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The inherited record property was set to a different view type.</exception>
    /// <remarks>
    /// <para>The Lexicon's <c>record</c> field is a concrete <c>app.bsky.embed.record#view</c>, not the
    /// union of views held by that object's own <c>record</c> field. This property hides the inherited
    /// property so JSON uses the concrete contract even when the nested object has no <c>$type</c>.
    /// Both properties refer to the same value; setting the inherited property through the base type
    /// to another view type makes this property invalid.</para>
    /// </remarks>
    [JsonIgnore]
    public new EmbeddedRecordView Record
    {
        get => base.Record as EmbeddedRecordView
            ?? throw new InvalidOperationException("The embedded record with media must contain an embedded record view.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            base.Record = value;
        }
    }

    /// <summary>
    /// Gets or sets the embedded record for JSON serialization.
    /// </summary>
    /// <exception cref="InvalidOperationException">The record has not been initialized or has a different view type.</exception>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>This property shares its value with <see cref="Record"/> and narrows the inherited
    /// serialization property to the concrete Lexicon reference. Its setter lets source-generated
    /// contracts populate the existing object so reference metadata can be resolved on the same
    /// serialization stack. Use <see cref="Record"/> in application code.</para>
    /// </remarks>
    [JsonPropertyName("record")]
    [JsonRequired]
    public new EmbeddedRecordView RecordForJson
    {
        get => Record;
        set => base.RecordForJson = value;
    }

    /// <summary>
    /// Gets or sets the embedded media view.
    /// </summary>
    /// <exception cref="InvalidOperationException">The media has not been initialized.</exception>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonIgnore]
    public EmbeddedView Media
    {
        get => _media ?? throw new InvalidOperationException("The embedded media view has not been initialized.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _media = value;
        }
    }

    /// <summary>
    /// Gets or sets the media for JSON serialization.
    /// </summary>
    /// <exception cref="InvalidOperationException">The media has not been initialized.</exception>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>This property and <see cref="Media"/> share the same value. Use <see cref="Media"/> in
    /// application code. The writable property lets source-generated JSON contracts populate the
    /// existing object so reference metadata can be resolved on the same serialization stack.</para>
    /// </remarks>
    [JsonPropertyName("media")]
    [JsonRequired]
    public EmbeddedView MediaForJson
    {
        get => Media;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _media = value;
        }
    }
}