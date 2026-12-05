// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Moderation.Model;

/// <summary>
/// Describes the moderation tool associated with a report.
/// </summary>
public sealed class ModerationTool
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ModerationTool"/> class.
    /// </summary>
    /// <param name="name">The name of the moderation tool.</param>
    /// <param name="metadata">Optional metadata describing the moderation tool.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    public ModerationTool(string name, JsonElement? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        Name = name;
        Metadata = metadata;
    }

    /// <summary>
    /// Gets the name of the moderation tool.
    /// </summary>
    [JsonRequired]
    public string Name { get; init; }

    /// <summary>
    /// Gets optional metadata describing the moderation tool.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonPropertyName("meta")]
    public JsonElement? Metadata { get; init; }
}
