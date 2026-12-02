// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Metrics for AT Protocol Spaces operations.
/// </summary>
/// <remarks>
/// <para>Every tag has a bounded set of values. Space URIs, DIDs, record keys, tokens and key material are never recorded.</para>
/// </remarks>
public sealed class SpaceMetrics
{
    // For non-DI scenarios, see https://learn.microsoft.com/en-us/dotnet/core/diagnostics/metrics-instrumentation#best-practices
    private static readonly Meter s_meter = new(MeterName, MeterVersion);

    /// <summary>
    /// Creates a new instance of <see cref="SpaceMetrics"/>.
    /// </summary>
    /// <param name="meterFactory">The <see cref="IMeterFactory"/>, if any, to use to create meters.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = " IMeterFactory automatically manages the lifetime of any Meter objects it creates")]
    internal SpaceMetrics(IMeterFactory? meterFactory)
    {
        Initialize(meterFactory is null ? s_meter : meterFactory.Create(MeterName, MeterVersion));
    }

    /// <summary>
    /// Gets the meter name publishing metrics.
    /// </summary>
    public static string MeterName => "idunno.AtProto.Spaces";

    /// <summary>
    /// Gets the current version of the meter.
    /// </summary>
    public static string MeterVersion => "1.0.0";

    /// <summary>
    /// Gets the shared instance used by agents, sessions and readers, which have no <see cref="IMeterFactory"/>.
    /// </summary>
    internal static SpaceMetrics Default { get; } = new(null);

    /// <summary>Gets the counter of completed managed-space access checks, tagged with their outcome.</summary>
    internal Counter<long> AccessChecks { get; private set; }

    /// <summary>Gets the duration of managed-space access checks, tagged with their outcome.</summary>
    internal Histogram<double> AccessCheckDuration { get; private set; }

    /// <summary>Gets the counter of space-session credential lookups, tagged with their outcome.</summary>
    internal Counter<long> CredentialLookups { get; private set; }

    /// <summary>Gets the counter of rejected space responses, tagged with the operation and protocol failure code.</summary>
    internal Counter<long> VerificationFailures { get; private set; }

    /// <summary>Records a completed managed-space access check.</summary>
    /// <param name="startTimestamp">The <see cref="Stopwatch"/> timestamp taken when the check started.</param>
    /// <param name="outcome">One of the bounded <see cref="SpaceAccessCheckOutcome"/> values.</param>
    internal void RecordAccessCheck(long startTimestamp, string outcome)
    {
        KeyValuePair<string, object?> tag = new("outcome", outcome);
        AccessChecks.Add(1, tag);
        AccessCheckDuration.Record(Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds, tag);
    }

    /// <summary>Records a space-session credential lookup.</summary>
    /// <param name="outcome">One of the bounded <see cref="SpaceCredentialLookupOutcome"/> values.</param>
    internal void RecordCredentialLookup(string outcome) =>
        CredentialLookups.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    /// <summary>
    /// Records and logs a Spaces verification failure. Intended for use as an exception filter.
    /// </summary>
    /// <param name="operation">One of the bounded <see cref="SpaceOperation"/> values.</param>
    /// <param name="exception">The exception being propagated.</param>
    /// <param name="logger">The logger, if any, that receives a warning.</param>
    /// <returns>Always <see langword="false"/>, so a filter never catches the exception.</returns>
    /// <remarks>
    /// <para>Only <see cref="SpaceException"/> and <see cref="StarParseException"/> are recorded. Their protocol code, not
    /// their message, is recorded, so no response data can leak into metrics or logs.</para>
    /// </remarks>
    internal bool RecordVerificationFailure(string operation, Exception exception, ILogger? logger)
    {
        string? code = exception switch
        {
            SpaceException spaceException => spaceException.Code,
            StarParseException => "InvalidStar",
            _ => null
        };

        if (code is not null)
        {
            VerificationFailures.Add(
                1,
                new KeyValuePair<string, object?>("operation", operation),
                new KeyValuePair<string, object?>("code", code));

            if (logger is not null)
            {
                SpaceLogger.VerificationFailed(logger, operation, code);
            }
        }

        return false;
    }

    /// <summary>
    /// Awaits a Spaces operation, recording and logging any verification failure it throws without catching it.
    /// </summary>
    /// <typeparam name="T">The operation's result type.</typeparam>
    /// <param name="operation">One of the bounded <see cref="SpaceOperation"/> values.</param>
    /// <param name="operationTask">The running operation.</param>
    /// <param name="logger">The logger, if any, that receives a warning.</param>
    /// <returns>The operation's result.</returns>
    /// <exception cref="Exception">Any exception thrown by <paramref name="operationTask"/> is propagated unchanged.</exception>
    internal async Task<T> ObserveVerification<T>(string operation, Task<T> operationTask, ILogger? logger)
    {
        try
        {
            return await operationTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (RecordVerificationFailure(operation, ex, logger))
        {
            throw;
        }
    }

    [MemberNotNull(
        nameof(AccessChecks),
        nameof(AccessCheckDuration),
        nameof(CredentialLookups),
        nameof(VerificationFailures))]
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Guidelines suggest all lower case.")]
    private void Initialize(Meter meter)
    {
        string prefix = MeterName.ToLowerInvariant();

        AccessChecks = meter.CreateCounter<long>(
            name: $"{prefix}.total.access_checks",
            unit: "{checks}",
            description: "Total number of managed-space access checks answered or rejected by a managing application.");

        AccessCheckDuration = meter.CreateHistogram<double>(
            name: $"{prefix}.access_check.duration",
            unit: "s",
            description: "Duration of managed-space access checks, including token verification and the application's decision.");

        CredentialLookups = meter.CreateCounter<long>(
            name: $"{prefix}.total.credential_lookups",
            unit: "{lookups}",
            description: "Total number of space-session credential lookups, by whether a cached credential was used, issued, renewed or failed.");

        VerificationFailures = meter.CreateCounter<long>(
            name: $"{prefix}.total.verification_failures",
            unit: "{failures}",
            description: "Total number of space responses rejected because a token, signature, MAC, archive or record failed verification.");
    }
}

/// <summary>The bounded outcome tag values for managed-space access checks.</summary>
internal static class SpaceAccessCheckOutcome
{
    /// <summary>The decider granted read and write access.</summary>
    public const string ReadWrite = "read_write";

    /// <summary>The decider granted read access only.</summary>
    public const string Read = "read";

    /// <summary>The decider granted write access only.</summary>
    public const string Write = "write";

    /// <summary>The decider denied access.</summary>
    public const string None = "none";

    /// <summary>The check was for the space authority's own repository, which always has full access.</summary>
    public const string Authority = "authority";

    /// <summary>The request had no usable bearer token.</summary>
    public const string AuthenticationRequired = "authentication_required";

    /// <summary>A query parameter was malformed.</summary>
    public const string InvalidRequest = "invalid_request";

    /// <summary>The service token failed verification.</summary>
    public const string InvalidToken = "invalid_token";

    /// <summary>The service token was not issued by the space authority.</summary>
    public const string UntrustedIssuer = "untrusted_issuer";

    /// <summary>The service token had already been used.</summary>
    public const string Replayed = "replayed";

    /// <summary>The token issuer's DID document could not be retrieved.</summary>
    public const string IssuerUnavailable = "issuer_unavailable";

    /// <summary>The caller canceled the check.</summary>
    public const string Canceled = "canceled";

    /// <summary>The decider or replay guard threw, or the decider returned no decision.</summary>
    public const string Failed = "failed";
}

/// <summary>The bounded outcome tag values for space-session credential lookups.</summary>
internal static class SpaceCredentialLookupOutcome
{
    /// <summary>A fresh cached credential was used.</summary>
    public const string Cached = "cached";

    /// <summary>The session obtained its first credential.</summary>
    public const string Issued = "issued";

    /// <summary>The session replaced an expiring credential.</summary>
    public const string Renewed = "renewed";

    /// <summary>The session could not obtain a credential.</summary>
    public const string Failed = "failed";
}

/// <summary>The bounded operation tag values for Spaces verification failures.</summary>
internal static class SpaceOperation
{
    /// <summary>Obtaining a delegation token.</summary>
    public const string GetDelegationToken = "get_delegation_token";

    /// <summary>Verifying a delegation received from an external application.</summary>
    public const string ImportDelegationToken = "import_delegation_token";

    /// <summary>Authorizing a space credential.</summary>
    public const string AuthorizeSync = "authorize_sync";

    /// <summary>Reading a single authenticated record.</summary>
    public const string GetRecord = "get_record";

    /// <summary>Listing records.</summary>
    public const string ListRecords = "list_records";

    /// <summary>Reading an authenticated latest commit.</summary>
    public const string GetLatestCommit = "get_latest_commit";

    /// <summary>Opening an authenticated repository snapshot.</summary>
    public const string GetRepo = "get_repo";

    /// <summary>Reading and checking the records in a repository snapshot.</summary>
    public const string ReadRepo = "read_repo";

    /// <summary>Listing repository operations.</summary>
    public const string ListRepoOps = "list_repo_ops";

    /// <summary>Reading a blob and checking its bytes against the requested CID.</summary>
    public const string GetBlob = "get_blob";
}
