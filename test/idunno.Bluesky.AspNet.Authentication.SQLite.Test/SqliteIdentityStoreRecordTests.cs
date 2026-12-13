// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;

namespace idunno.Bluesky.AspNet.Authentication.SQLite.Test;

public class SqliteIdentityStoreRecordTests
{
    private static readonly Did s_did = new("did:plc:ec72yg6n2sydzjvtovvdlxrk");

    [Fact]
    public async Task RecordsForTheSameDidCanBeReadAndRemovedIndependently()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);

        Guid firstRecordKey = await store.Add(CreateIdentity("first-token"), cancellationToken);
        Guid secondRecordKey = await store.Add(CreateIdentity("second-token"), cancellationToken);

        Assert.NotEqual(firstRecordKey, secondRecordKey);
        Assert.Equal("first-token", (await store.GetIdentity(firstRecordKey, cancellationToken))?.FindFirst(AtProtoClaims.AccessToken)?.Value);
        Assert.Equal("second-token", (await store.GetIdentity(secondRecordKey, cancellationToken))?.FindFirst(AtProtoClaims.AccessToken)?.Value);

        await store.Remove(firstRecordKey, cancellationToken);

        Assert.Null(await store.GetIdentity(firstRecordKey, cancellationToken));
        Assert.Equal("second-token", (await store.GetIdentity(secondRecordKey, cancellationToken))?.FindFirst(AtProtoClaims.AccessToken)?.Value);
    }

    [Fact]
    public async Task TryUpdateRejectsAStaleRevisionWithoutReplacingNewerCredentials()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await store.Add(CreateIdentity("initial-token"), cancellationToken);
        ClaimsIdentity storedIdentity = Assert.IsType<ClaimsIdentity>(await store.GetIdentity(recordKey, cancellationToken));

        Assert.True(await store.TryUpdate(recordKey, 0, WithAccessToken(storedIdentity, "fresh-token"), cancellationToken));
        Assert.False(await store.TryUpdate(recordKey, 0, WithAccessToken(storedIdentity, "stale-token"), cancellationToken));

        ClaimsIdentity updatedIdentity = Assert.IsType<ClaimsIdentity>(await store.GetIdentity(recordKey, cancellationToken));
        Assert.Equal("fresh-token", updatedIdentity.FindFirst(AtProtoClaims.AccessToken)?.Value);
    }

    private static ClaimsIdentity CreateIdentity(string accessToken) =>
        new(
        [
            new Claim(AtProtoClaims.Did, s_did),
            new Claim(AtProtoClaims.AccessToken, accessToken),
            new Claim(AtProtoClaims.RefreshToken, "refresh-token")
        ],
        "Bluesky");

    private static ClaimsIdentity WithAccessToken(ClaimsIdentity identity, string accessToken) =>
        new(
            identity.Claims
                .Where(claim => claim.Type != AtProtoClaims.AccessToken)
                .Append(new Claim(AtProtoClaims.AccessToken, accessToken)),
            identity.AuthenticationType,
            identity.NameClaimType,
            identity.RoleClaimType);
}
