// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;

namespace idunno.Bluesky.Video.Model;

[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(JobStatusWireFormat), "app.bsky.video.defs#jobStatus")]
internal record JobStatusWireFormat
{
    [JsonConstructor]
    internal JobStatusWireFormat(
        string jobId,
        Did did,
        string? state,
        int? progress,
        Blob? blob,
        string? error,
        string? message,
        string? failureCode)
    {
        JobId = jobId;
        Did = did;
        State = state;
        Blob = blob;
        Error = error;
        Message = message;
        FailureCode = failureCode;
        Progress = progress;
    }

    [JsonInclude]
    [JsonRequired]
    public string JobId { get; init; }

    [JsonInclude]
    [JsonRequired]
    public Did Did { get; init; }

    /// <summary>
    /// Gets the progress of the job, as a percentage, if the service supplied it.
    /// </summary>
    /// <remarks>
    /// <para><c>progress</c> is optional in <c>app.bsky.video.defs#jobStatus</c>. It is kept as <see langword="null"/>
    /// when omitted so that serializing the wire format does not invent a value of <c>0</c>.</para>
    /// </remarks>
    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Progress { get; init; }

    [JsonInclude]
    public Blob? Blob { get; init; }

    [JsonInclude]
    public string? Error { get; init; }

    [JsonInclude]
    public string? Message { get; init; }

    [JsonInclude]
    [JsonRequired]
    public string? State { get; init; }

    [JsonInclude]
    public string? FailureCode { get; init; }
}