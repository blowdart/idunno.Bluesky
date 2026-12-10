// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto;

/// <summary>
/// Represents a detailed error response from an atproto endpoint.
/// </summary>
public class AtErrorDetail
{
    /// <summary>
    /// Creates a new instance of the <see cref="AtErrorDetail"/>.
    /// </summary>
    [JsonConstructor]
    public AtErrorDetail()
    {
    }

    /// <summary>
    /// Creates an new instance of <see cref="AtErrorDetail"/>
    /// </summary>
    /// <param name="error">The error</param>
    /// <param name="message">Any message associated with the error.</param>
    public AtErrorDetail(string? error, string? message)
    {
        Error = error;
        Message = message;
    }

    /// <summary>
    /// Creates a new instance of the <see cref="AtErrorDetail"/> from another instance.
    /// </summary>
    /// <param name="other">The <see cref="AtErrorDetail"/> instance to copy.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="other"/> is <see langword="null"/>.</exception>
    protected AtErrorDetail(AtErrorDetail other)
    {
        ArgumentNullException.ThrowIfNull(other);

        Error = other.Error;
        Message = other.Message;
        RawContent = other.RawContent;
        ExtensionData = other.ExtensionData is null ? null : new Dictionary<string, JsonElement>(other.ExtensionData);
        Instance = other.Instance;
        HttpMethod = other.HttpMethod;
        CredentialRefresh = other.CredentialRefresh;
    }

    /// <summary>
    /// The title of the error returned from an API call.
    /// </summary>
    [JsonInclude]
    public string? Error { get; internal set; }

    /// <summary>
    /// A human readable explanation specific to this occurrence of the error.
    /// </summary>
    [JsonInclude]
    public string? Message { get; internal set; }

    /// <summary>
    /// The raw content of the response.
    /// </summary>
    [JsonIgnore]
    internal string RawContent { get; set; } = string.Empty;

    /// <summary>
    /// A list of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [JsonExtensionData]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Needs to be settable for json deserialization")]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();

    /// <summary>
    /// The URI returned the error.
    /// </summary>
    [JsonIgnore]
    public Uri? Instance { get; internal set; }

    /// <summary>
    /// The method used when calling the instance.
    /// </summary>
    [JsonIgnore]
    public HttpMethod? HttpMethod { get; internal set; }

    /// <summary>
    /// Gets the outcome of an automatic credential refresh caused by this error, if one was attempted.
    /// </summary>
    [JsonIgnore]
    public CredentialRefreshResult? CredentialRefresh { get; internal set; }
}