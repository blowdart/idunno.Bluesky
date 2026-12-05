// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.AtProto.Admin;
using idunno.AtProto.Moderation;
using idunno.AtProto.Moderation.Model;
using idunno.AtProto.Repo;
using idunno.Bluesky.Moderation;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Creates and sends a moderation report to the specified <paramref name="labelerDid"/>.
    /// </summary>
    /// <param name="labelerDid">The <see cref="Did"/> of the labeler to report to.</param>
    /// <param name="subject">The subject of the report, a <see cref="StrongReference"/> to a record, or a <see cref="RepoReference"/> for an actor.</param>
    /// <param name="reportType">The reason for the report.</param>
    /// <param name="reason">Any notes to justify the report.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="labelerDid"/> or <paramref name="subject"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="reportType"/> is not a defined <see cref="ReportType"/>, or when
    /// <paramref name="reason"/> is not <see langword="null"/> and is longer than 20000 bytes or 2000 graphemes.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current agent is not authenticated.</exception>
    /// <remarks>
    /// <para>
    ///     Clients should not send reports to Labelers which do not match the subject and report type metadata in their declaration record.
    ///     Labeler declarations can be retrieved with <see cref="GetLabelerDeclaration(Did, CancellationToken)"/>.
    /// </para>
    /// </remarks>
    public async Task<AtProtoHttpResult<ModerationReport>> CreateModerationReport(
        Did labelerDid,
        SubjectType subject,
        ReportType reportType,
        string? reason,
        CancellationToken cancellationToken = default) =>
        await CreateModerationReportWithModTool(
            labelerDid,
            subject,
            reportType,
            reason,
            modTool: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Creates and sends a moderation report with optional moderation-tool metadata.
    /// </summary>
    /// <param name="labelerDid">The <see cref="Did"/> of the labeler to report to.</param>
    /// <param name="subject">The report subject.</param>
    /// <param name="reportType">The reason for the report.</param>
    /// <param name="reason">Optional notes to justify the report.</param>
    /// <param name="modTool">Optional information about the moderation tool associated with the report.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="labelerDid"/> or <paramref name="subject"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="reportType"/> is not supported or <paramref name="reason"/> exceeds the supported length.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the current agent is not authenticated.</exception>
    public async Task<AtProtoHttpResult<ModerationReport>> CreateModerationReportWithModTool(
        Did labelerDid,
        SubjectType subject,
        ReportType reportType,
        string? reason,
        ModerationTool? modTool,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(labelerDid);
        ArgumentNullException.ThrowIfNull(subject);

        if (!WellKnown.ReportType.TryGetValue(reportType, out string? reasonType))
        {
            throw new ArgumentOutOfRangeException(nameof(reportType), reportType, "Not a known report type.");
        }

        // The limits are applied again by the AtProto layer, but applying them here means a caller gets an
        // exception naming the parameter they passed rather than one naming an internal parameter.
        if (reason is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(reason.GetUtf8Length(), 20000);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(reason.GetGraphemeLength(), 2000);
        }

        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await CreateModerationReportWithModTool(
            labelerDid: labelerDid,
            reportSubject: subject,
            reasonType: reasonType,
            reason: reason,
            modTool: modTool,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}