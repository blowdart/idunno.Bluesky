// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Authentication;
using System.Security.Claims;

using Duende.IdentityModel.OidcClient.DPoP;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

using Microsoft.Extensions.Logging.Abstractions;

namespace Samples.BlazorAuthentication.Test;

public class CircuitCredentialWriterTests
{
    private const string DidValue = "did:plc:ewvi7nxzyoun6zhxrhs64oiz";
    private static readonly string s_proof = JsonWebKeys.CreateRsaJson();

    [Fact]
    public async Task ARotationIsStoredWhenMoreNonceOnlyUpdatesCommitFirstThanAFixedRetryLimitWouldAllow()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using EphemeralIdentityStore inner = new(NullLoggerFactory.Instance);
        (Guid recordKey, ClaimsIdentity snapshot) = await SignIn(inner, cancellationToken);

        const int competingNonceWrites = 10;
        int nonceWrites = 0;
        InterceptingStore store = new(inner)
        {
            BeforeUpdate = async cancel =>
            {
                if (nonceWrites < competingNonceWrites)
                {
                    nonceWrites++;
                    ClaimsIdentity current = (await inner.GetIdentity(recordKey, cancel))!;
                    Assert.True(await ((IIdentityStore)inner).TryUpdateCredentials(
                        recordKey,
                        Revision(current),
                        Credentials("access", "refresh", $"nonce-{nonceWrites}", s_proof),
                        cancellationToken: cancel));
                }
            }
        };

        using CircuitCredentialWriter writer = new(store, snapshot, s_proof);
        await writer.WriteAsync(Credentials("rotated-access", "rotated-refresh", "rotated-nonce", s_proof), DateTimeOffset.UnixEpoch, cancellationToken);

        ClaimsIdentity? stored = await inner.GetIdentity(recordKey, cancellationToken);
        Assert.Equal("rotated-refresh", stored?.FindFirst(AtProtoClaims.RefreshToken)?.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUpdateForASessionWhichEndedDuringTheWriteStopsTheOperation(bool signedInAgain)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using EphemeralIdentityStore inner = new(NullLoggerFactory.Instance);
        (Guid recordKey, ClaimsIdentity snapshot) = await SignIn(inner, cancellationToken);

        bool ended = false;
        InterceptingStore store = new(inner)
        {
            BeforeUpdate = async cancel =>
            {
                if (ended)
                {
                    return;
                }

                ended = true;
                if (signedInAgain)
                {
                    ClaimsIdentity replaced = (await inner.GetIdentity(recordKey, cancel))!;
                    replaced.RemoveClaim(replaced.FindFirst(AtProtoClaims.DPoPProof)!);
                    replaced.AddClaim(new(AtProtoClaims.DPoPProof, JsonWebKeys.CreateRsaJson()));
                    Assert.True(await inner.TryUpdate(recordKey, Revision(replaced), replaced, cancel));
                }
                else
                {
                    await inner.Remove(recordKey, cancel);
                }
            }
        };

        using CircuitCredentialWriter writer = new(store, snapshot, s_proof);
        await Assert.ThrowsAsync<AuthenticationException>(() => writer.WriteAsync(
            Credentials("access", "refresh", "rotated-nonce", s_proof),
            DateTimeOffset.UnixEpoch,
            cancellationToken));
    }

    [Fact]
    public async Task ARotationIsAbandonedWhenACompetingRefreshReplacedTheTokens()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using EphemeralIdentityStore inner = new(NullLoggerFactory.Instance);
        (Guid recordKey, ClaimsIdentity snapshot) = await SignIn(inner, cancellationToken);

        Assert.True(await ((IIdentityStore)inner).TryUpdateCredentials(
            recordKey,
            0,
            Credentials("winner-access", "winner-refresh", "winner-nonce", s_proof),
            cancellationToken: cancellationToken));

        using CircuitCredentialWriter writer = new(inner, snapshot, s_proof);
        await writer.WriteAsync(Credentials("loser-access", "loser-refresh", "loser-nonce", s_proof), DateTimeOffset.UnixEpoch, cancellationToken);

        ClaimsIdentity? stored = await inner.GetIdentity(recordKey, cancellationToken);
        Assert.Equal("winner-refresh", stored?.FindFirst(AtProtoClaims.RefreshToken)?.Value);
    }

    private static async Task<(Guid RecordKey, ClaimsIdentity Snapshot)> SignIn(EphemeralIdentityStore store, CancellationToken cancellationToken)
    {
        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(Credentials("access", "refresh", "nonce", s_proof)), cancellationToken);
        ClaimsIdentity snapshot = (await store.GetIdentity(recordKey, cancellationToken))!;

        return (recordKey, snapshot);
    }

    private static DPoPAccessCredentials Credentials(string accessToken, string refreshToken, string nonce, string proof) => new(
        service: new Uri("https://pds.example"),
        accessToken: accessToken,
        refreshToken: refreshToken,
        dPoPProofKey: proof,
        dPoPNonce: nonce,
        did: new Did(DidValue),
        expiresOn: DateTimeOffset.FromUnixTimeSeconds(4102444800));

    private static long Revision(ClaimsIdentity identity) =>
        long.Parse(identity.FindFirst("urn:bluesky:aspnet:record-revision")!.Value, CultureInfo.InvariantCulture);

    /// <summary>
    /// Wraps a store so a test can change the record just before each conditional write.
    /// </summary>
    private sealed class InterceptingStore(IIdentityStore inner) : IIdentityStore
    {
        internal Func<CancellationToken, Task>? BeforeUpdate { get; init; }

        public IdentityStoreEvents Events
        {
            get => inner.Events;
            set => inner.Events = value;
        }

        public Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default) => inner.Add(claimsIdentity, cancellationToken);

        public Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default) => inner.GetIdentity(recordKey, cancellationToken);

        public Task Remove(Guid recordKey, CancellationToken cancellationToken = default) => inner.Remove(recordKey, cancellationToken);

        public async Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
        {
            if (BeforeUpdate is not null)
            {
                await BeforeUpdate(cancellationToken);
            }

            return await inner.TryUpdate(recordKey, expectedRevision, identity, cancellationToken);
        }

        public Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default) => inner.StartRefresh(recordKey, cancellationToken);

        public Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default) =>
            inner.EndRefresh(recordKey, refreshLockToken, cancellationToken);

        public Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default) => inner.IsRefreshing(recordKey, cancellationToken);
    }
}
