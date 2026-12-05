// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed;

/// <summary>
/// Encapsulates an embedded view over a record.
/// </summary>
public record EmbeddedRecordView : EmbeddedView
{
    private idunno.Bluesky.View? _record;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmbeddedRecordView"/> class.
    /// </summary>
    /// <remarks>
    /// <para>Set <see cref="Record"/> before using the instance. The parameterless constructor allows
    /// source-generated JSON contracts to restore shared references before populating the record.</para>
    /// </remarks>
    [JsonConstructor]
    public EmbeddedRecordView()
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="EmbeddedRecordView"/>
    /// </summary>
    /// <param name="record">The view over the record.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="record"/> is <see langword="null" />.</exception>
    public EmbeddedRecordView(idunno.Bluesky.View record) : base()
    {
        ArgumentNullException.ThrowIfNull(record);

        Record = record;
    }

    /// <summary>
    /// Gets or sets a view over the record.
    /// </summary>
    /// <exception cref="InvalidOperationException">The record has not been initialized.</exception>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    [JsonIgnore]
    public idunno.Bluesky.View Record
    {
        get => _record ?? throw new InvalidOperationException("The embedded record view has not been initialized.");
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _record = value;
        }
    }

    /// <summary>
    /// Gets or sets the record for JSON serialization.
    /// </summary>
    /// <exception cref="InvalidOperationException">The record has not been initialized.</exception>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>This property and <see cref="Record"/> share the same value. Use <see cref="Record"/> in
    /// application code. The writable property lets source-generated JSON contracts populate the
    /// existing object so reference metadata can be resolved on the same serialization stack.</para>
    /// </remarks>
    [JsonPropertyName("record")]
    [JsonRequired]
    public idunno.Bluesky.View RecordForJson
    {
        get => Record;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _record = value;
        }
    }
}