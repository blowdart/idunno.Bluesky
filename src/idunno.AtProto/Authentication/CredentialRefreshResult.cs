// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;

#pragma warning disable IDE0130 // Authentication features share the protocol's root namespace.
namespace idunno.AtProto;
#pragma warning restore IDE0130

/// <summary>
/// Describes the outcome of an attempt to refresh credentials.
/// </summary>
public enum CredentialRefreshStatus
{
    /// <summary>The credentials were refreshed, or another concurrent refresh already replaced them.</summary>
    Succeeded,

    /// <summary>The refresh request was not sent to the token endpoint.</summary>
    NotSent,

    /// <summary>The token endpoint rejected the request.</summary>
    Rejected,

    /// <summary>The request may have been processed, but its outcome is unknown.</summary>
    OutcomeUnknown,

    /// <summary>The token endpoint returned an unusable or inconsistent response.</summary>
    InvalidResponse,

    /// <summary>The credentials were replaced or could not be used for this refresh.</summary>
    Superseded
}

/// <summary>
/// Contains the outcome and available error details of a credential refresh.
/// </summary>
public sealed class CredentialRefreshResult
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CredentialRefreshResult"/> class.
    /// </summary>
    internal CredentialRefreshResult(
        CredentialRefreshStatus status,
        HttpStatusCode? statusCode = null,
        AtErrorDetail? error = null,
        Exception? exception = null)
    {
        Status = status;
        StatusCode = statusCode;
        Error = error;
        Exception = exception;
    }

    /// <summary>Gets the refresh outcome.</summary>
    public CredentialRefreshStatus Status { get; }

    /// <summary>Gets a value indicating whether the refresh succeeded.</summary>
    public bool Succeeded => Status == CredentialRefreshStatus.Succeeded;

    /// <summary>Gets the token endpoint's HTTP status, if a response was received.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>Gets the error returned by the endpoint, if available.</summary>
    public AtErrorDetail? Error { get; }

    /// <summary>Gets the exception describing the failure, if available.</summary>
    public Exception? Exception { get; }
}
