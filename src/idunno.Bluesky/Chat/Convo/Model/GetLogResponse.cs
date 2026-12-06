// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Chat.Convo.Model;

[SuppressMessage("Performance", "CA1812", Justification = "Used in GetLog.")]
internal sealed record GetLogResponse
{
    [JsonConstructor]
    public GetLogResponse(string? cursor, ICollection<LogBase> logs)
    {
        Cursor = cursor;

        Logs = [.. logs];
    }

    [JsonInclude]
    public string? Cursor { get; set; }

    [JsonInclude]
    [JsonRequired]
    [JsonConverter(typeof(Json.ChatLogEntriesConverter))]
    public ICollection<LogBase> Logs { get; set; }
}