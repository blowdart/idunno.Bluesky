// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Admin;
using idunno.AtProto.Moderation;
using idunno.AtProto.Moderation.Model;
using idunno.AtProto.Repo;

namespace idunno.AtProto;

public partial class AtProtoAgent : Agent
{
    /// <summary>
    /// Creates and sends a moderation report to the specified <paramref name="labelerDid"/>.
    /// </summary>
    /// <param name="labelerDid">The <see cref="Did"/> of the labeler to report to.</param>
    /// <param name="reportSubject">The subject of the report, a <see cref="StrongReference"/> to a record, or a <see cref="RepoReference"/> for an actor.</param>
    /// <param name="reasonType">The reason for the report.</param>
    /// <param name="reason">Any notes to justify the report.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when any of <paramref name="labelerDid"/>, <paramref name="reportSubject"/>, <paramref name="reasonType"/> are <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="reason"/> is not <see langword="null"/> and is longer than 20000 UTF-8 bytes or 2000 graphemes.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current agent is not authenticated.</exception>
    /// <remarks>
    /// <para>
    ///     Clients should not send reports to Labelers which do not match the subject and report type metadata in their declaration record.
    ///     Labeler declarations can be retrieved 
    /// </para>
    /// </remarks>
    public async Task<AtProtoHttpResult<ModerationReport>> CreateModerationReport(
        Did labelerDid,
        SubjectType reportSubject,
        string reasonType,
        string? reason,
        CancellationToken cancellationToken = default) =>
        await CreateModerationReportWithModTool(
            labelerDid,
            reportSubject,
            reasonType,
            reason,
            modTool: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Creates and sends a moderation report with optional moderation-tool metadata.
    /// </summary>
    /// <param name="labelerDid">The <see cref="Did"/> of the labeler to report to.</param>
    /// <param name="reportSubject">The report subject.</param>
    /// <param name="reasonType">The reason for the report.</param>
    /// <param name="reason">Optional notes to justify the report.</param>
    /// <param name="modTool">Optional information about the moderation tool associated with the report.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="labelerDid"/>, <paramref name="reportSubject"/> or <paramref name="reasonType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="reason"/> exceeds 20000 UTF-8 bytes or 2000 graphemes.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current agent is not authenticated.</exception>
    public async Task<AtProtoHttpResult<ModerationReport>> CreateModerationReportWithModTool(
        Did labelerDid,
        SubjectType reportSubject,
        string reasonType,
        string? reason,
        ModerationTool? modTool,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(labelerDid);
        ArgumentNullException.ThrowIfNull(reportSubject);
        ArgumentNullException.ThrowIfNull(reasonType);

        if (reason is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(reason.GetUtf8Length(), 20000);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(reason.GetGraphemeLength(), 2000);
        }

        if (!IsAuthenticated)
        {
            Logger.ApplyWritesFailedAsSessionIsAnonymous(_logger);
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.CreateModerationReportWithModTool(
            labelerDid: labelerDid,
            subject: reportSubject,
            reportType: reasonType,
            reason: reason,
            modTool: modTool,
            service: Service,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}