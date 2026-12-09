// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto.Authentication;
using idunno.AtProto.Repo;
using idunno.AtProto.Repo.Models;
using idunno.AtProto.Space.Models;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>
    /// Applies a batch of creates, updates and deletes to the authenticated repository in a space, as a single transaction.
    /// </summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="operations">The ordered write operations. The service applies all of them or none.</param>
    /// <param name="jsonSerializerOptions">The options used to serialize record values in create and update operations.</param>
    /// <param name="validate">The validation setting, or <see langword="null"/> for known lexicons only.</param>
    /// <param name="service">The service on which to apply the writes.</param>
    /// <param name="accessCredentials">Credentials for <paramref name="service"/>.</param>
    /// <param name="httpClient">The HTTP client used to make the request.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="onCredentialsUpdated">The callback for updated credentials.</param>
    /// <param name="loggerFactory">The logger factory used to create a logger.</param>
    /// <param name="maximumResponseSize">The maximum response body size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The per-operation results and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="space"/> addresses a record, <paramref name="operations"/> contains an unsupported operation type,
    /// or contains a record value which cannot be serialized.
    /// </exception>
    /// <exception cref="AccessTokenException">The credentials are not valid for <paramref name="service"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">The credentials do not identify an account.</exception>
    /// <remarks>
    /// <para>
    ///   Unlike <c>com.atproto.repo.applyWrites</c>, space writes do not support a swap commit, and the result never includes a
    ///   commit, so <see cref="ApplyWritesResults.Commit"/> is always <see langword="null"/>.
    /// </para>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RecordNotFound</c> or <c>RecordAlreadyExists</c>.</para>
    /// </remarks>
    [RequiresDynamicCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    public static async Task<AtProtoHttpResult<ApplyWritesResults>> ApplySpaceWrites(
        SpaceAtUri space,
        ICollection<WriteOperation> operations,
        JsonSerializerOptions jsonSerializerOptions,
        bool? validate,
        Uri service,
        AccessCredentials accessCredentials,
        HttpClient httpClient,
        string? serviceProxy = null,
        Func<AtProtoCredential, CancellationToken, Task>? onCredentialsUpdated = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(accessCredentials);
        ArgumentNullException.ThrowIfNull(httpClient);

        ValidateSpaceReference(space);
        EnsureCredentialsMatchService(service, accessCredentials);
        Did did = accessCredentials.Did ?? throw new AuthenticationRequiredException();

        List<SpaceApplyWritesOperation> writes = [with(operations.Count)];
        foreach (WriteOperation operation in operations)
        {
            writes.Add(operation switch
            {
                CreateOperation create => new SpaceApplyWritesCreate(
                    create.Collection,
                    create.RecordKey,
                    JsonNode.Parse(JsonSerializer.Serialize(create.RecordValue, jsonSerializerOptions)) ??
                        throw new ArgumentException("A create operation has a record value which cannot be serialized.", nameof(operations))),
                UpdateOperation update => new SpaceApplyWritesUpdate(
                    update.Collection,
                    update.RecordKey!,
                    JsonNode.Parse(JsonSerializer.Serialize(update.RecordValue, jsonSerializerOptions)) ??
                        throw new ArgumentException("An update operation has a record value which cannot be serialized.", nameof(operations))),
                DeleteOperation delete => new SpaceApplyWritesDelete(delete.Collection, delete.RecordKey!),
                _ => throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Write operations of type {operation.GetType()} are not supported."),
                    nameof(operations))
            });
        }

        SpaceApplyWritesRequest request = new(space, did, validate, writes);
        AtProtoHttpClient<SpaceApplyWritesResponse> client = CreateClient<SpaceApplyWritesResponse>(serviceProxy, loggerFactory, maximumResponseSize);

        AtProtoHttpResult<SpaceApplyWritesResponse> response = await client.Post(
            service: service,
            endpoint: "/xrpc/com.atproto.space.applyWrites",
            record: request,
            credentials: accessCredentials,
            httpClient: httpClient,
            onCredentialsUpdated: onCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        return new AtProtoHttpResult<ApplyWritesResults>(
            result: response.Succeeded ? MapSpaceApplyWritesResponse(response.Result) : null,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            atErrorDetail: response.AtErrorDetail,
            rateLimit: response.RateLimit);
    }

    /// <summary>
    /// Maps the space <c>applyWrites</c> response onto the public <see cref="ApplyWritesResults"/> shared with repository writes.
    /// </summary>
    /// <param name="response">The space response.</param>
    /// <returns>The equivalent public results, with no commit.</returns>
    private static ApplyWritesResults MapSpaceApplyWritesResponse(SpaceApplyWritesResponse response)
    {
        List<ApplyWritesResponseBase> results = [];
        foreach (SpaceApplyWritesResult result in response.Results ?? [])
        {
            switch (result)
            {
                case SpaceApplyWritesCreateResult create:
                    results.Add(new ApplyWritesCreateResponse(create.Uri, create.Cid) { ValidationStatus = create.ValidationStatus });
                    break;

                case SpaceApplyWritesUpdateResult update:
                    results.Add(new ApplyWritesUpdateResponse(update.Uri, update.Cid) { ValidationStatus = update.ValidationStatus });
                    break;

                case SpaceApplyWritesDeleteResult:
                    results.Add(new ApplyWritesDeleteResponse());
                    break;

                default:
                    throw new InvalidDataException("A space write result has an unsupported type.");
            }
        }

        return new ApplyWritesResults(new ApplyWritesResponse(Commit: null, Results: results));
    }
}
