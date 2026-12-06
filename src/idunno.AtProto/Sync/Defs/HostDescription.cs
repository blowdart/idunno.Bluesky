// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.AtProto.Sync;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Information about an upstream host, as consumed by a relay.
/// </summary>
public sealed record HostDescription : Repo.AtProtoObject
{
    [JsonConstructor]
    internal HostDescription(string hostname, long? seq, long? accountCount, HostStatus? status)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostname);

        Hostname = hostname;
        Seq = seq;
        AccountCount = accountCount;
        Status = status;
    }

    /// <summary>
    /// Gets the hostname of the upstream host.
    /// </summary>
    [JsonRequired]
    public string Hostname { get; init; }

    /// <summary>
    /// Gets a recent repository event stream sequence number, if any.
    /// </summary>
    /// <remarks>
    /// <para>This may lag behind actual stream processing, for example it may be a persisted cursor rather than an in-memory one.</para>
    /// </remarks>
    public long? Seq { get; init; }

    /// <summary>
    /// Gets the number of accounts on the relay associated with the upstream host, if any.
    /// </summary>
    /// <remarks>
    /// <para>The upstream host may actually have more accounts.</para>
    /// </remarks>
    public long? AccountCount { get; init; }

    /// <summary>
    /// Gets the status of the upstream host, if any.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The value being set has no known wire representation.</exception>
    /// <remarks>
    /// <para>Unrecognized values are represented by <see cref="HostStatus.Unknown"/>; their original strings are available in <see cref="StatusValue"/>.</para>
    /// </remarks>
    [JsonIgnore]
    [JsonPropertyName("statusProjection")]
    public HostStatus? Status
    {
        get => StatusValue is null ? null : HostStatusConverter.Parse(StatusValue);
        init => StatusValue = value is null ? null : HostStatusConverter.ToWireValue(value.Value);
    }

    /// <summary>Gets the upstream host's original status, including unrecognized values.</summary>
    [JsonPropertyName("status")]
    public string? StatusValue { get; init; }
}
