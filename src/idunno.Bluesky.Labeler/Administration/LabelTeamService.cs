// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Labeler.Issuance;

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Verifies enrollment identities before applying provider-backed administrative changes.</summary>
/// <param name="store">The issuer-bound administrative provider.</param>
/// <param name="httpClient">The caller-owned <see cref="HttpClient"/> used for identity resolution.</param>
/// <exception cref="ArgumentNullException">A required dependency is <see langword="null"/>.</exception>
/// <remarks>
/// <para><paramref name="httpClient"/> is used as supplied to resolve caller-provided handles and DID identities.
/// Its handler must enforce SSRF protection at connection time; otherwise a handle can direct requests to loopback,
/// link-local or private network addresses, including cloud metadata services. A client created by an
/// <see cref="IHttpClientFactory"/> registered with
/// <see cref="ServiceCollectionExtensions.AddAtProtoHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/> has the library's
/// connection-time SSRF protections; custom handlers must provide equivalent protections.</para>
/// <para>Disable automatic redirects on the handler. A handler that follows redirects can send a request to a
/// disallowed destination before this service can inspect the response.</para>
/// </remarks>
public sealed class LabelTeamService(ILabelAdministrationStore store, HttpClient httpClient)
{
    private readonly ILabelAdministrationStore _store = store ?? throw new ArgumentNullException(nameof(store));
    private readonly HttpClient _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));

    /// <summary>Verifies and bootstraps the first administrator through an OS-authorized setup call.</summary>
    /// <param name="administrator">The administrator's DID or handle.</param>
    /// <param name="localIdentity">The OS-established setup UID or SID.</param>
    /// <param name="operationId">The stable setup retry identity.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The durable bootstrap outcome.</returns>
    /// <remarks><para>This is a trusted setup API, never an anonymous HTTP endpoint. The caller must
    /// enforce OS setup authorization before invoking it. Root-only VPS setup is supported.</para></remarks>
    public async Task<LabelServiceResult<LabelAdministrationReceipt>> BootstrapAsync(
        AtIdentifier administrator,
        string localIdentity,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        LabelServiceResult<Did> identity = await VerifyAsync(administrator, cancellationToken).ConfigureAwait(false);
        return identity.Succeeded
            ? await _store.BootstrapAsync(
                administrator: identity.Result,
                localIdentity: localIdentity,
                operationId: operationId,
                cancellationToken: cancellationToken).ConfigureAwait(false)
            : LabelServiceResult<LabelAdministrationReceipt>.Failure(identity.Error);
    }

    /// <summary>Verifies both setup accounts, then atomically bootstraps the administrator and the issuing account as an issuer.</summary>
    /// <param name="administrator">The administrator's DID or handle.</param>
    /// <param name="issuingAccount">The account that will issue labels.</param>
    /// <param name="localIdentity">The OS-established setup UID or SID.</param>
    /// <param name="operationId">The stable setup retry identity.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The durable bootstrap outcome.</returns>
    /// <remarks><para>When both identifiers resolve to the same DID, the administrator role also permits issuance.</para></remarks>
    public async Task<LabelServiceResult<LabelAdministrationReceipt>> BootstrapWithIssuingAccountAsync(
        AtIdentifier administrator,
        AtIdentifier issuingAccount,
        string localIdentity,
        string operationId,
        CancellationToken cancellationToken = default)
    {
        LabelServiceResult<Did> administratorIdentity = await VerifyAsync(administrator, cancellationToken).ConfigureAwait(false);
        if (!administratorIdentity.Succeeded)
        {
            return LabelServiceResult<LabelAdministrationReceipt>.Failure(administratorIdentity.Error);
        }

        LabelServiceResult<Did> issuerIdentity = await VerifyAsync(issuingAccount, cancellationToken).ConfigureAwait(false);
        return issuerIdentity.Succeeded
            ? await _store.BootstrapWithIssuingAccountAsync(
                administrator: administratorIdentity.Result,
                issuingAccount: issuerIdentity.Result,
                localIdentity: localIdentity,
                operationId: operationId,
                cancellationToken: cancellationToken).ConfigureAwait(false)
            : LabelServiceResult<LabelAdministrationReceipt>.Failure(issuerIdentity.Error);
    }

    /// <summary>Resolves and verifies a new member without trusting mutable handles for authorization.</summary>
    /// <param name="caller">The authenticated administrator.</param>
    /// <param name="member">The member DID or handle.</param>
    /// <param name="role">The assigned role.</param>
    /// <param name="operationId">The stable retry identity.</param>
    /// <param name="reason">The audit reason.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The durable enrollment outcome.</returns>
    public async Task<LabelServiceResult<LabelAdministrationReceipt>> EnrollAsync(
        LabelAdministrationCaller caller,
        AtIdentifier member,
        LabelTeamRole role,
        string operationId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        LabelServiceResult<LabelAuthorizationGrant> admission = await _store.AuthorizeAsync(
            caller: caller,
            permission: LabelAdministrationPermission.ManageTeam,
            reason: reason,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!admission.Succeeded)
        {
            return LabelServiceResult<LabelAdministrationReceipt>.Failure(admission.Error);
        }

        LabelServiceResult<Did> identity = await VerifyAsync(member, cancellationToken).ConfigureAwait(false);
        return identity.Succeeded
            ? await _store.ChangeTeamAsync(
                caller: caller,
                change: new(
                    operationId: operationId,
                    action: LabelTeamAction.Enroll,
                    target: identity.Result,
                    reason: reason,
                    role: role),
                cancellationToken: cancellationToken).ConfigureAwait(false)
            : LabelServiceResult<LabelAdministrationReceipt>.Failure(identity.Error);
    }

    /// <summary>Verifies matching DID documents and bidirectional handles using the shared identity client.</summary>
    private async Task<LabelServiceResult<Did>> VerifyAsync(AtIdentifier identifier, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(identifier);
        try
        {
            Did? did = identifier as Did;
            if (identifier is Handle handle)
            {
                did = await IdentityResolution.ResolveHandleAsync(
                    handle: handle, httpClient: _httpClient, cancellationToken: token).ConfigureAwait(false);
                if (did is null || !await IdentityResolution.VerifyHandleAsync(
                    handle: handle, did: did, httpClient: _httpClient, cancellationToken: token).ConfigureAwait(false))
                {
                    return InvalidIdentity("The handle and account ID could not be confirmed as belonging to each other.");
                }
            }

            if (did is null)
            {
                return InvalidIdentity("This type of account ID is not supported.");
            }

            DidDocument? document = await IdentityResolution.ResolveDidDocumentAsync(
                did: did, httpClient: _httpClient, cancellationToken: token).ConfigureAwait(false);
            return document?.Id == did ? LabelServiceResult<Did>.Success(did) :
                InvalidIdentity("The account's public identity information could not confirm this account ID.");
        }
        catch (HttpRequestException exception)
        {
            return LabelServiceResult<Did>.Failure(new(
                code: LabelServiceErrorCode.TargetResolutionFailed,
                message: "The member's account could not be verified.",
                exception: exception));
        }
        catch (OperationCanceledException exception) when (!token.IsCancellationRequested)
        {
            return LabelServiceResult<Did>.Failure(new(
                code: LabelServiceErrorCode.TargetResolutionFailed,
                message: "Checking the member's account took too long. Try again.",
                exception: exception));
        }
    }

    /// <summary>Returns an identity failure without granting partial enrollment.</summary>
    private static LabelServiceResult<Did> InvalidIdentity(string message) =>
        LabelServiceResult<Did>.Failure(new(code: LabelServiceErrorCode.TargetResolutionFailed, message: message));
}
