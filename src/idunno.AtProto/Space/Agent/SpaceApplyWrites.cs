// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

using idunno.AtProto.Repo;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>
    /// Applies a batch of creates, updates and deletes to the authenticated repository in a space, as a single transaction.
    /// </summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="operations">The ordered write operations. The service applies all of them or none.</param>
    /// <param name="validate">The validation setting, or <see langword="null"/> for known lexicons only.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The per-operation results and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="space"/> addresses a record or <paramref name="operations"/> contains an unsupported operation.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>The service does not report a commit for writes to a space, so <see cref="ApplyWritesResults.Commit"/> is always <see langword="null"/>.</para>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RecordNotFound</c> or <c>RecordAlreadyExists</c>.</para>
    /// </remarks>
    [RequiresDynamicCode("Use an ApplySpaceWrites overload which takes JsonSerializerOptions instead.")]
    [RequiresUnreferencedCode("Use an ApplySpaceWrites overload which takes JsonSerializerOptions instead.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The convenience overload and the explicit serializer-options overload provide equivalent AOT and reflection-based use.")]
    public Task<AtProtoHttpResult<ApplyWritesResults>> ApplySpaceWrites(
        SpaceAtUri space,
        ICollection<WriteOperation> operations,
        bool? validate = true,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        return ApplySpaceWrites(
            space: space,
            operations: operations,
            jsonSerializerOptions: AtProtoServer.DefaultJsonSerializerOptionsWithNoTypeResolution,
            validate: validate,
            serviceProxy: serviceProxy,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Applies a batch of creates, updates and deletes to the authenticated repository in a space, as a single transaction.
    /// </summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="operations">The ordered write operations. The service applies all of them or none.</param>
    /// <param name="jsonSerializerOptions">The options used to serialize record values in create and update operations.</param>
    /// <param name="validate">The validation setting, or <see langword="null"/> for known lexicons only.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The per-operation results and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="space"/> addresses a record, <paramref name="operations"/> contains an unsupported operation,
    /// or contains a record value which cannot be serialized.
    /// </exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>The service does not report a commit for writes to a space, so <see cref="ApplyWritesResults.Commit"/> is always <see langword="null"/>.</para>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RecordNotFound</c> or <c>RecordAlreadyExists</c>.</para>
    /// </remarks>
    [RequiresDynamicCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [RequiresUnreferencedCode("Make sure all required types are preserved in the jsonSerializerOptions parameter.")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The convenience overload and the explicit serializer-options overload provide equivalent AOT and reflection-based use.")]
    public async Task<AtProtoHttpResult<ApplyWritesResults>> ApplySpaceWrites(
        SpaceAtUri space,
        ICollection<WriteOperation> operations,
        JsonSerializerOptions jsonSerializerOptions,
        bool? validate = true,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(jsonSerializerOptions);

        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.ApplySpaceWrites(
            space: space,
            operations: operations,
            jsonSerializerOptions: jsonSerializerOptions,
            validate: validate,
            service: Service,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
