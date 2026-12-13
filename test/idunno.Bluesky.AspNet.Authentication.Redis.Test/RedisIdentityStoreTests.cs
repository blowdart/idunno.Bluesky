// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Claims;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

using StackExchange.Redis;

namespace idunno.Bluesky.AspNet.Authentication.Redis.Test;

/// <summary>
/// Runs <see cref="RedisIdentityStore"/> against a real Redis server.
/// </summary>
/// <remarks>
/// <para>
///   The store's behaviour lives in Lua scripts executed by the server, so these run against disposable servers rather than a
///   fake. Every test runs against both a standalone server and a cluster, which rejects scripts whose keys span hash slots.
/// </para>
/// </remarks>
public abstract class RedisIdentityStoreTests
{
    private const string RecordKeyClaim = "urn:bluesky:aspnet:record-key";
    private const string RevisionClaim = "urn:bluesky:aspnet:record-revision";

    protected abstract Task<ConnectionMultiplexer> Connect();

    private async Task<RedisIdentityStore> CreateStore(string? instanceName = null) =>
        new(await Connect(), instanceName: instanceName ?? RedisTestServer.UniqueInstanceName());

    private static ClaimsIdentity IdentityFor(Did did, string refreshToken = "refresh-token", string nonce = "nonce") =>
        IIdentityStore.BuildClaimsIdentity(CredentialsFor(did, refreshToken, nonce));

    private static DPoPAccessCredentials CredentialsFor(Did did, string refreshToken = "refresh-token", string nonce = "nonce") => new(
        service: new Uri("https://bsky.social"),
        accessToken: Jwt(did, refreshToken),
        refreshToken: refreshToken,
        dPoPProofKey: "proof-key",
        dPoPNonce: nonce,
        did: did,
        expiresOn: new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

    // Inert test data; the SDK reads identity and expiry from separately persisted metadata.
    private static string Jwt(Did did, string distinguisher)
    {
        string header = Encode("""{"alg":"none","typ":"JWT"}""");
        string payload = Encode($$"""{"iss":"https://bsky.social","sub":"{{did}}","jti":"{{distinguisher}}"}""");

        return $"{header}.{payload}.{Encode("not-a-real-signature")}";

        static string Encode(string value) =>
            Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    private static Did NewDid() => new($"did:plc:{Guid.NewGuid():N}");

    private static long Revision(ClaimsIdentity identity) =>
        long.Parse(identity.FindFirst(RevisionClaim)!.Value, NumberStyles.None, CultureInfo.InvariantCulture);

    [Fact]
    public async Task AnAddedIdentityIsReturnedWithItsRecordKeyAndAnInitialRevision()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();
        Did did = NewDid();

        Guid recordKey = await store.Add(IdentityFor(did), cancellationToken);
        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(recordKey.ToString("N"), stored.FindFirst(RecordKeyClaim)?.Value);
        Assert.Equal(0, Revision(stored));
        Assert.Equal(did.ToString(), stored.FindFirst(AtProtoClaims.Did)?.Value);
    }

    [Fact]
    public async Task AnUnknownRecordIsNotFound()
    {
        RedisIdentityStore store = await CreateStore();

        Assert.Null(await store.GetIdentity(Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EachSignInForTheSameAccountIsAnIndependentRecord()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();
        Did did = NewDid();

        Guid first = await store.Add(IdentityFor(did), cancellationToken);
        Guid second = await store.Add(IdentityFor(did), cancellationToken);
        await store.Remove(first, cancellationToken);

        Assert.NotEqual(first, second);
        Assert.Null(await store.GetIdentity(first, cancellationToken));
        Assert.NotNull(await store.GetIdentity(second, cancellationToken));
    }

    [Fact]
    public async Task StoresWithDifferentInstanceNamesDoNotShareRecords()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore first = await CreateStore();
        RedisIdentityStore second = await CreateStore();

        Guid recordKey = await first.Add(IdentityFor(NewDid()), cancellationToken);

        Assert.Null(await second.GetIdentity(recordKey, cancellationToken));
        Assert.Null(await second.StartRefresh(recordKey, cancellationToken));
    }

    [Fact]
    public async Task AnUpdateIsAppliedOnlyAtTheExpectedRevisionAndAdvancesItByOne()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();
        Did did = NewDid();

        Guid recordKey = await store.Add(IdentityFor(did), cancellationToken);
        ClaimsIdentity original = (await store.GetIdentity(recordKey, cancellationToken))!;

        ClaimsIdentity updated = new(original);
        updated.AddClaim(new Claim("urn:test:marker", "first-update"));

        Assert.True(await store.TryUpdate(recordKey, 0, updated, cancellationToken));
        Assert.False(await store.TryUpdate(recordKey, 0, original, cancellationToken));

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(1, Revision(stored));
        Assert.Equal("first-update", stored.FindFirst("urn:test:marker")?.Value);
    }

    [Fact]
    public async Task AnUpdateDoesNotRecreateARemovedRecord()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();

        Guid recordKey = await store.Add(IdentityFor(NewDid()), cancellationToken);
        ClaimsIdentity current = (await store.GetIdentity(recordKey, cancellationToken))!;
        await store.Remove(recordKey, cancellationToken);

        Assert.False(await store.TryUpdate(recordKey, 0, current, cancellationToken));
        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));
    }

    [Fact]
    public async Task AnUpdateForADifferentRecordIsRejected()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();

        Guid first = await store.Add(IdentityFor(NewDid()), cancellationToken);
        Guid second = await store.Add(IdentityFor(NewDid()), cancellationToken);
        ClaimsIdentity firstIdentity = (await store.GetIdentity(first, cancellationToken))!;

        await Assert.ThrowsAsync<ArgumentException>(() => store.TryUpdate(second, 0, firstIdentity, cancellationToken));
    }

    [Fact]
    public async Task CredentialUpdatesAreRejectedOnceAnotherUpdateHasAdvancedTheRevision()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IIdentityStore store = await CreateStore();
        Did did = NewDid();

        Guid recordKey = await store.Add(IdentityFor(did, "refresh-token-being-rotated"), cancellationToken);
        DPoPAccessCredentials rotated = CredentialsFor(did, "rotated-refresh-token");

        Assert.True(await store.TryUpdateCredentials(recordKey, 0, rotated, cancellationToken: cancellationToken));
        Assert.False(await store.TryUpdateCredentials(recordKey, 0, CredentialsFor(did, "spent-refresh-token"), cancellationToken: cancellationToken));

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(rotated.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal(1, Revision(stored));
    }

    [Fact]
    public async Task TheRefreshLockIsHeldByOneCallerUntilItsOwnerReleasesIt()
    {
        // On a cluster this also proves the lock script's identity and lock keys hash to the same slot.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();

        Guid recordKey = await store.Add(IdentityFor(NewDid()), cancellationToken);

        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));

        string? lockToken = await store.StartRefresh(recordKey, cancellationToken);

        Assert.NotNull(lockToken);
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));
        Assert.Null(await store.StartRefresh(recordKey, cancellationToken));
        Assert.False(await store.EndRefresh(recordKey, Guid.NewGuid().ToString("N"), cancellationToken));
        Assert.False(await store.EndRefresh(recordKey, null, cancellationToken));
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));

        Assert.True(await store.EndRefresh(recordKey, lockToken, cancellationToken));
        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
    }

    [Fact]
    public async Task EachRecordHasItsOwnRefreshLock()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();
        Did did = NewDid();

        Guid first = await store.Add(IdentityFor(did), cancellationToken);
        Guid second = await store.Add(IdentityFor(did), cancellationToken);

        Assert.NotNull(await store.StartRefresh(first, cancellationToken));
        Assert.NotNull(await store.StartRefresh(second, cancellationToken));
    }

    [Fact]
    public async Task ARefreshLockCannotBeTakenForAMissingRecord()
    {
        RedisIdentityStore store = await CreateStore();

        Assert.Null(await store.StartRefresh(Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemovingARecordReleasesItsRefreshLock()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisIdentityStore store = await CreateStore();

        Guid recordKey = await store.Add(IdentityFor(NewDid()), cancellationToken);
        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        await store.Remove(recordKey, cancellationToken);

        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task StoringAndRetrievalEventsTransformTheSerializedIdentity()
    {
        // The events are how applications encrypt identities at rest, so the stored bytes must be the transformed ones.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string instanceName = RedisTestServer.UniqueInstanceName();
        RedisIdentityStore store = await CreateStore(instanceName);
        int stored = 0;
        int retrieved = 0;
        store.Events = new IdentityStoreEvents
        {
            OnStoring = context =>
            {
                stored++;
                context.ReplaceIdentity(Flip(context.Identity));
                return Task.CompletedTask;
            },
            OnRetrieved = context =>
            {
                retrieved++;
                context.ReplaceIdentity(Flip(context.Identity));
                return Task.CompletedTask;
            }
        };

        Did did = NewDid();
        Guid recordKey = await store.Add(IdentityFor(did), cancellationToken);
        ClaimsIdentity? identity = await store.GetIdentity(recordKey, cancellationToken);

        RedisIdentityStore withoutEvents = await CreateStore(instanceName);

        Assert.Equal(1, stored);
        Assert.Equal(1, retrieved);
        Assert.Equal(did.ToString(), identity?.FindFirst(AtProtoClaims.Did)?.Value);
        Assert.Null(await withoutEvents.GetIdentity(recordKey, cancellationToken));

        static byte[] Flip(ReadOnlyMemory<byte> value)
        {
            byte[] result = value.ToArray();
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = (byte)~result[i];
            }

            return result;
        }
    }

    [Fact]
    public async Task AnIdentityWithoutAValidDidIsRejected()
    {
        RedisIdentityStore store = await CreateStore();
        ClaimsIdentity withoutDid = new([new Claim(AtProtoClaims.AccessToken, "token")], "Bluesky");

        await Assert.ThrowsAsync<ArgumentException>(() => store.Add(withoutDid, TestContext.Current.CancellationToken));
    }
}

public sealed class RedisIdentityStoreStandaloneTests : RedisIdentityStoreTests
{
    protected override Task<ConnectionMultiplexer> Connect() => RedisTestServer.Standalone;
}

public sealed class RedisIdentityStoreClusterTests : RedisIdentityStoreTests
{
    protected override Task<ConnectionMultiplexer> Connect() => RedisTestServer.Cluster;
}