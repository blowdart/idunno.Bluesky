// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Claims;

using Duende.IdentityModel.OidcClient.DPoP;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

namespace Samples.BlazorAuthentication.Test;

public class SessionIdentityStoreTests
{
    private const string RecordKeyClaimType = "urn:bluesky:aspnet:record-key";
    private const string RevisionClaimType = "urn:bluesky:aspnet:record-revision";

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CredentialCommitAndSessionMutationsAreAtomic(bool replacement, bool mutationFirst)
    {
        const string did = "did:plc:ewvi7nxzyoun6zhxrhs64oiz";
        DPoPAccessCredentials credentials = new(
            service: new Uri("https://pds.example"),
            accessToken: "opaque-access-token",
            refreshToken: "refresh",
            dPoPProofKey: JsonWebKeys.CreateRsaJson(),
            dPoPNonce: "nonce",
            did: new Did(did),
            expiresOn: DateTimeOffset.FromUnixTimeSeconds(4102444800));
        ClaimsIdentity original = IIdentityStore.BuildClaimsIdentity(credentials);
        var newer = new ClaimsIdentity(original);
        newer.RemoveClaim(newer.FindFirst(AtProtoClaims.DPoPProof)!);
        newer.AddClaim(new(AtProtoClaims.DPoPProof, JsonWebKeys.CreateRsaJson()));
        var inner = new PausingStore();
        using var store = new SessionIdentityStore(inner);
        Guid recordKey = await store.Add(original, TestContext.Current.CancellationToken);

        async Task<Guid?> Mutate()
        {
            if (!replacement)
            {
                await store.Remove(recordKey, TestContext.Current.CancellationToken);
                return null;
            }

            Guid replacementRecordKey = await store.Add(newer, TestContext.Current.CancellationToken);
            await store.Remove(recordKey, TestContext.Current.CancellationToken);
            return replacementRecordKey;
        }

        Guid? currentRecordKey;
        if (mutationFirst)
        {
            currentRecordKey = await Mutate();
            Assert.False(await store.TryUpdateCredentials(recordKey, 0, credentials, cancellationToken: TestContext.Current.CancellationToken));
        }
        else
        {
            inner.PauseRead = true;
            Task<bool> update = store.TryUpdateCredentials(recordKey, 0, credentials, cancellationToken: TestContext.Current.CancellationToken);
            await inner.ReadStarted.Task.WaitAsync(TestContext.Current.CancellationToken);
            Task<Guid?> mutation = Mutate();
            Assert.False(mutation.IsCompleted);
            inner.ResumeRead.SetResult();
            Assert.True(await update);
            currentRecordKey = await mutation;
        }

        ClaimsIdentity? current = currentRecordKey is Guid key
            ? await store.GetIdentity(key, TestContext.Current.CancellationToken)
            : null;
        Assert.Equal(replacement ? newer.FindFirst(AtProtoClaims.DPoPProof)!.Value : null,
            current?.FindFirst(AtProtoClaims.DPoPProof)?.Value);
    }

    // Pause the underlying read to force the former check/write race deterministically.
    private sealed class PausingStore : IIdentityStore
    {
        private readonly Dictionary<Guid, ClaimsIdentity> _identities = [];
        internal bool PauseRead { get; set; }
        internal TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ResumeRead { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IdentityStoreEvents Events { get; set; } = new();

        public Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default)
        {
            Guid recordKey = Guid.NewGuid();
            _identities[recordKey] = ForNewRecord(new ClaimsIdentity(claimsIdentity), recordKey);
            return Task.FromResult(recordKey);
        }

        public async Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default)
        {
            if (PauseRead)
            {
                PauseRead = false;
                ReadStarted.SetResult();
                await ResumeRead.Task.WaitAsync(cancellationToken);
            }

            return _identities.TryGetValue(recordKey, out ClaimsIdentity? identity) ? new ClaimsIdentity(identity) : null;
        }

        public Task Remove(Guid recordKey, CancellationToken cancellationToken = default)
        {
            _identities.Remove(recordKey);
            return Task.CompletedTask;
        }

        public Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
        {
            if (!_identities.TryGetValue(recordKey, out ClaimsIdentity? current) ||
                GetRevision(current) != expectedRevision ||
                GetRecordKey(identity) != recordKey)
            {
                return Task.FromResult(false);
            }

            _identities[recordKey] = WithRevision(identity, expectedRevision + 1);
            return Task.FromResult(true);
        }

        public Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
        public Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private static ClaimsIdentity ForNewRecord(ClaimsIdentity identity, Guid recordKey)
    {
        ClaimsIdentity result = new(identity);
        foreach (Claim claim in result.FindAll(RecordKeyClaimType).Concat(result.FindAll(RevisionClaimType)).ToArray())
        {
            result.RemoveClaim(claim);
        }

        result.AddClaim(new Claim(RecordKeyClaimType, recordKey.ToString("N"), ClaimValueTypes.String));
        result.AddClaim(new Claim(RevisionClaimType, "0", ClaimValueTypes.Integer64));
        return result;
    }

    private static Guid GetRecordKey(ClaimsIdentity identity) =>
        Guid.TryParseExact(identity.FindFirst(RecordKeyClaimType)?.Value, "N", out Guid recordKey)
            ? recordKey
            : throw new InvalidOperationException("The identity has no valid sign-in record key.");

    private static long GetRevision(ClaimsIdentity identity) =>
        long.TryParse(
            identity.FindFirst(RevisionClaimType)?.Value,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out long revision)
            ? revision
            : throw new InvalidOperationException("The identity has no valid sign-in record revision.");

    private static ClaimsIdentity WithRevision(ClaimsIdentity identity, long revision)
    {
        ClaimsIdentity result = new(identity);
        foreach (Claim claim in result.FindAll(RevisionClaimType).ToArray())
        {
            result.RemoveClaim(claim);
        }

        result.AddClaim(new Claim(RevisionClaimType, revision.ToString(CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
        return result;
    }
}
