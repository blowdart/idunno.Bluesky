// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>Reads the latest policy and applies an update without changing its policy type.</summary>
    /// <typeparam name="TPolicy">The expected policy type.</typeparam>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="update">The callback that merges changes into the freshly read policy.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The update response, or the failed read response and its HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record rather than a space.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <exception cref="InvalidOperationException">The current policy has another type, or the callback returns
    /// <see langword="null"/> or changes its lexicon type.</exception>
    /// <remarks>
    /// <para>The callback must preserve fields that it does not intend to change. This read/modify/write operation
    /// is not atomic: the protocol has no compare-and-swap revision, so concurrent updates can overwrite one another.
    /// Use <see cref="UpdateSpace"/> for an intentional policy-type migration.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<EmptyResponse>> UpdateSpacePolicy<TPolicy>(
        SpaceAtUri space,
        Func<TPolicy, TPolicy> update,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
        where TPolicy : SpacePolicy
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(update);
        AtProtoHttpResult<SpaceDescription> current = await GetSpace(space, serviceProxy, cancellationToken).ConfigureAwait(false);
        if (!current.Succeeded)
        {
            return new AtProtoHttpResult<EmptyResponse>(
                result: null,
                statusCode: current.StatusCode,
                httpResponseHeaders: current.HttpResponseHeaders,
                atErrorDetail: current.AtErrorDetail,
                rateLimit: current.RateLimit);
        }

        if (current.Result.Policy is not TPolicy policy)
        {
            throw new InvalidOperationException("The current policy does not have the expected type.");
        }

        string type = GetSpacePolicyType(policy);
        TPolicy replacement = update(policy) ?? throw new InvalidOperationException("The policy update returned null.");
        if (GetSpacePolicyType(replacement) != type)
        {
            throw new InvalidOperationException("The policy update must not change its lexicon type.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return await UpdateSpace(
            space: space,
            policy: replacement,
            serviceProxy: serviceProxy,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gets the wire discriminator, including custom policies that share a CLR wrapper type.</summary>
    private static string GetSpacePolicyType(SpacePolicy policy) => policy switch
    {
        PersonalSpacePolicy => "com.atproto.personalspace.policy",
        MemberSpacePolicy => "com.atproto.memberspace.policy",
        ManagedSpacePolicy => "com.atproto.managedspace.policy",
        UnknownSpacePolicy unknown => unknown.Value.GetProperty("$type").GetString()!,
        _ => throw new InvalidOperationException("The policy type is not supported.")
    };
}
