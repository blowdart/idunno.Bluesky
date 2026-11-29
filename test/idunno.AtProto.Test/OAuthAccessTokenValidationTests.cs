// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json;

using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class OAuthAccessTokenValidationTests
{
    private static readonly Uri s_authority = new("https://authority.test/");
    private static readonly DateTimeOffset s_now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("ref:scopeReference", false)]
    [InlineData("atproto repo:com.example.post?action=create", true)]
    [InlineData("atproto blob:image/* repo:com.example.post?action=create", false)]
    public void MissingScopeWarningsOnlyCompareDirectlyComparableScopes(string grantedScopes, bool expectBlobWarning)
    {
        using CapturingLoggerFactory loggerFactory = new();
        OAuthClient client = CreateOAuthClient(loggerFactory: loggerFactory);

        client.WarnOnScopesNotGranted(
            ["atproto", "include:com.example.authBasic", "blob:image/*"],
            grantedScopes,
            Guid.NewGuid());

        Assert.Equal(expectBlobWarning ? 1 : 0, loggerFactory.Messages.Count);
        Assert.DoesNotContain(loggerFactory.Messages, message => message.Contains("include:", StringComparison.Ordinal));
        if (expectBlobWarning)
        {
            Assert.Contains("blob:image/*", Assert.Single(loggerFactory.Messages), StringComparison.Ordinal);
        }
    }

    private static OAuthClient CreateOAuthClient(
        TimeSpan? clockSkew = null,
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null)
    {
        OAuthOptions options = new("https://client.test/clientMetadata.json");

        if (clockSkew is not null)
        {
            options.ClockSkew = clockSkew.Value;
        }

        return new OAuthClient(
            httpClientConfigurator: httpClient => httpClient,
            innerHandlerFactory: () => new HttpClientHandler(),
            loggerFactory: loggerFactory,
            options: options,
            timeProvider: timeProvider ?? new FakeTimeProvider(s_now));
    }

    private static string Base64UrlEncode(string value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(value)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static JsonWebToken CreateToken(
        string? issuer = "https://authority.test/",
        string? audience = "did:plc:testing",
        string? subject = "did:plc:abcdefghijklmnopqrstuvwx",
        string? scope = "atproto",
        DateTimeOffset? notBefore = null,
        DateTimeOffset? expires = null,
        bool includeNotBefore = true,
        bool includeExpiry = true)
    {
        Dictionary<string, object> payload = [];

        if (issuer is not null)
        {
            payload["iss"] = issuer;
        }

        if (audience is not null)
        {
            payload["aud"] = audience;
        }

        if (subject is not null)
        {
            payload["sub"] = subject;
        }

        if (scope is not null)
        {
            payload["scope"] = scope;
        }

        if (includeNotBefore)
        {
            payload["nbf"] = (notBefore ?? s_now.AddMinutes(-1)).ToUnixTimeSeconds();
        }

        if (includeExpiry)
        {
            payload["exp"] = (expires ?? s_now.AddMinutes(30)).ToUnixTimeSeconds();
        }

        return new JsonWebToken($"{Base64UrlEncode("{\"alg\":\"none\"}")}.{Base64UrlEncode(JsonSerializer.Serialize(payload))}.");
    }

    [Fact]
    public void ValidTokenPassesValidation()
    {
        CreateOAuthClient().ValidateAccessToken(CreateToken(), s_authority, Guid.NewGuid());
    }

    [Theory]
    [InlineData("atproto")]
    [InlineData("atproto transition:generic")]
    [InlineData("transition:generic atproto")]
    public void ScopeContainingAtProtoAsADiscreteEntryPassesValidation(string scope)
    {
        CreateOAuthClient().ValidateAccessToken(CreateToken(scope: scope), s_authority, Guid.NewGuid());
    }

    [Theory]
    [InlineData("ref:scopeReference")]
    [InlineData("ref:bafyScopeReference")]
    public void ScopeBeginningWithAReferencePassesValidation(string scope)
    {
        CreateOAuthClient().ValidateAccessToken(CreateToken(scope: scope), s_authority, Guid.NewGuid());
    }

    [Theory]
    [InlineData("notatproto")]
    [InlineData("atproto-lite")]
    [InlineData("xatprotox")]
    [InlineData("transition:atprotogeneric")]
    [InlineData("ATPROTO")]
    [InlineData("transition:generic")]
    [InlineData("REF:scopeReference")]
    [InlineData("Ref:scopeReference")]
    [InlineData("xref:scopeReference")]
    [InlineData("transition:generic ref:scopeReference")]
    [InlineData(" ref:scopeReference")]
    public void ScopeMerelyContainingAtProtoAsASubstringFailsValidation(string scope)
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(scope: scope), s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token scope does not contain atproto or begin with ref:.", exception.Message);
    }

    [Fact]
    public void TokenWithNoScopeClaimThrowsOAuthException()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(scope: null), s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token scope does not contain atproto or begin with ref:.", exception.Message);
    }

    [Theory]
    [InlineData("atproto transition:generic")]
    [InlineData("ref:scopeReference")]
    public void ResponseScopeIsUsedWhenTheTokenHasNoScopeClaim(string grantedScope)
    {
        CreateOAuthClient().ValidateAccessToken(CreateToken(scope: null), s_authority, Guid.NewGuid(), grantedScope);
    }

    [Theory]
    [InlineData("transition:generic")]
    [InlineData("notatproto")]
    public void ResponseScopeWithoutAtProtoFailsValidation(string grantedScope)
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(scope: null), s_authority, Guid.NewGuid(), grantedScope));

        Assert.Equal("Issued token scope does not contain atproto or begin with ref:.", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("transition:generic")]
    public void ResponseScopeTakesPrecedenceOverTheTokenScopeClaim(string grantedScope)
    {
        Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(scope: "atproto"), s_authority, Guid.NewGuid(), grantedScope));
    }

    [Theory]
    [InlineData(null, "atproto transition:generic")]
    [InlineData("atproto", "atproto")]
    public void EffectiveScopeIsReturnedForWarnings(string? grantedScope, string expected)
    {
        string effective = CreateOAuthClient().ValidateAccessToken(
            CreateToken(scope: grantedScope is null ? expected : "ignored atproto"),
            s_authority,
            Guid.NewGuid(),
            grantedScope);

        Assert.Equal(grantedScope ?? expected, effective);
    }

    [Theory]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did:web:localhost%3A8080&action=read", true)]
    [InlineData("did:plc:other", "atproto space:my.bulletin.board?authority=did:web:localhost%3A8080&action=read", true)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did:web:localhost%3a8080&action=read", true)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did%3Aweb%3Alocalhost%3A8080", true)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did:web:localhost:8080", true)]
    [InlineData("did:plc:other", "atproto space:my.first.board?action=read space:my.second.board?%61uthority=did:web:localhost%3A8080", true)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did:web:localhost%253A8080", false)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did%3Aweb%3Alocalhost%253A8080", false)]
    [InlineData("did:web:example.com", "atproto space:my.bulletin.board?authority=did%3Aweb%3Aexample.com", false)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?authority=did:plc:other", false)]
    [InlineData("did:web:localhost%3A8080", "atproto space:my.bulletin.board?skey=a%3Ab", false)]
    [InlineData("did:web:localhost%3A8080", "atproto repo:com.example.post?authority=did:web:localhost%3A8080", false)]
    [InlineData("did:plc:other", "atproto space:my.bulletin.board?authority=did:web:localhost%3", false)]
    [InlineData("did:web:localhost%3A8080", "ref:opaque", false)]
    public void GrantedSpaceScopeWarnsWhenItsAuthorityMayBeDecodedIncorrectly(string subject, string scope, bool expectWarning)
    {
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        OAuthClient client = CreateOAuthClient(loggerFactory: loggerFactory);
        Guid correlationId = Guid.NewGuid();

        Assert.Equal(scope, client.ValidateAccessToken(CreateToken(subject: subject, scope: scope), s_authority, correlationId));

        IEnumerable<FakeLogRecord> warnings = provider.Collector.GetSnapshot().Where(record => record.Id.Id == 608);
        if (expectWarning)
        {
            FakeLogRecord warning = Assert.Single(warnings);
            Assert.Equal(LogLevel.Warning, warning.Level);
            Assert.Contains("space requests may fail", warning.Message, StringComparison.Ordinal);
            Assert.Contains(correlationId.ToString(), warning.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(warnings);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SpaceScopeWarningUsesTheEffectiveResponseScope(bool affectedResponse)
    {
        const string affected = "atproto space:my.bulletin.board?authority=did:web:localhost%3A8080";
        const string unaffected = "atproto space:my.bulletin.board?authority=did:web:localhost%253A8080";
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        OAuthClient client = CreateOAuthClient(loggerFactory: loggerFactory);

        string effective = client.ValidateAccessToken(
            accessToken: CreateToken(subject: "did:web:localhost%3A8080", scope: affectedResponse ? unaffected : affected),
            expectedAuthority: s_authority,
            correlationId: Guid.NewGuid(),
            grantedScope: affectedResponse ? affected : unaffected);

        Assert.Equal(affectedResponse ? affected : unaffected, effective);
        Assert.Equal(affectedResponse ? 1 : 0, provider.Collector.GetSnapshot().Count(record => record.Id.Id == 608));
    }

    [Fact]
    public void TokenWithNoNotBeforeClaimPassesValidation()
    {
        CreateOAuthClient().ValidateAccessToken(CreateToken(includeNotBefore: false), s_authority, Guid.NewGuid());
    }

    [Fact]
    public void AnAbsentLifetimeClaimConvertsToNullRatherThanBeingTreatedAsALocalTime()
    {
        // DateTime.MinValue with an unspecified kind cannot be converted to a DateTimeOffset in any time zone
        // east of UTC, so it must never reach the DateTimeOffset constructor. This assertion is independent of
        // the time zone of the machine running the test.
        Assert.Null(OAuthClient.ToUtcDateTimeOffset(DateTime.MinValue));
    }

    [Fact]
    public void APresentLifetimeClaimConvertsToTheSameInstantInUtc()
    {
        DateTime value = new(2026, 9, 15, 21, 43, 5, DateTimeKind.Utc);

        DateTimeOffset? converted = OAuthClient.ToUtcDateTimeOffset(value);

        Assert.NotNull(converted);
        Assert.Equal(TimeSpan.Zero, converted.Value.Offset);
        Assert.Equal(value, converted.Value.UtcDateTime);
    }

    [Fact]
    public void TokenWithNoExpiryClaimThrowsOAuthException()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(includeExpiry: false), s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token does not contain exp.", exception.Message);
    }

    [Fact]
    public void TokenIssuedOutsideOfTheConfiguredClockSkewIsNotYetValid()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient(TimeSpan.FromMinutes(1)).ValidateAccessToken(
                CreateToken(notBefore: s_now.AddMinutes(5)),
                s_authority,
                Guid.NewGuid()));

        Assert.Equal("Issued token is not yet valid.", exception.Message);
    }

    [Fact]
    public void TokenIssuedWithinTheConfiguredClockSkewPassesValidation()
    {
        CreateOAuthClient(TimeSpan.FromMinutes(10)).ValidateAccessToken(
            CreateToken(notBefore: s_now.AddMinutes(5)),
            s_authority,
            Guid.NewGuid());
    }

    [Fact]
    public void TokenExpiredOutsideOfTheConfiguredClockSkewThrowsOAuthException()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient(TimeSpan.FromMinutes(1)).ValidateAccessToken(
                CreateToken(notBefore: s_now.AddMinutes(-30), expires: s_now.AddMinutes(-5)),
                s_authority,
                Guid.NewGuid()));

        Assert.Equal("Issued token has already expired.", exception.Message);
    }

    [Fact]
    public void TokenExpiredWithinTheConfiguredClockSkewPassesValidation()
    {
        CreateOAuthClient(TimeSpan.FromMinutes(10)).ValidateAccessToken(
            CreateToken(notBefore: s_now.AddMinutes(-30), expires: s_now.AddMinutes(-5)),
            s_authority,
            Guid.NewGuid());
    }

    [Fact]
    public void ZeroClockSkewRejectsATokenIssuedInTheFuture()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient(TimeSpan.Zero).ValidateAccessToken(
                CreateToken(notBefore: s_now.AddMinutes(5)),
                s_authority,
                Guid.NewGuid()));

        Assert.Equal("Issued token is not yet valid.", exception.Message);
    }

    [Fact]
    public void TokenLifetimeValidationUsesTheInjectedTimeProvider()
    {
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthClient client = CreateOAuthClient(TimeSpan.Zero, timeProvider: timeProvider);
        JsonWebToken token = CreateToken(
            notBefore: timeProvider.GetUtcNow().AddMinutes(-1),
            expires: timeProvider.GetUtcNow().AddMinutes(1));

        client.ValidateAccessToken(token, s_authority, Guid.NewGuid());

        timeProvider.Advance(TimeSpan.FromMinutes(2));

        OAuthException exception = Assert.Throws<OAuthException>(
            () => client.ValidateAccessToken(token, s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token has already expired.", exception.Message);
    }

    [Fact]
    public void TokenWithNoAudienceThrowsOAuthException()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(audience: null), s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token does not contain aud.", exception.Message);
    }

    [Fact]
    public void TokenWithNoIssuerThrowsOAuthException()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(issuer: null), s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token does not contain a valid iss.", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("not-a-did")]
    [InlineData("did:plc:")]
    [InlineData("https://example.test/")]
    public void TokenWithoutAUsableSubjectThrowsOAuthExceptionRatherThanEscapingAsAnArgumentException(string? subject)
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(CreateToken(subject: subject), s_authority, Guid.NewGuid()));

        Assert.Equal("Issued token does not contain a valid sub.", exception.Message);
    }

    [Fact]
    public void TokenFromAnUnexpectedIssuerThrowsOAuthException()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateAccessToken(
                CreateToken(issuer: "https://attacker.test/"),
                s_authority,
                Guid.NewGuid()));

        Assert.Equal("Unexpected access token issuer", exception.Message);
    }

    [Fact]
    public void ClockSkewDefaultsToFiveMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), OAuthOptions.DefaultClockSkew);
        Assert.Equal(OAuthOptions.DefaultClockSkew, new OAuthOptions().ClockSkew);
    }

    [Fact]
    public void NegativeClockSkewIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new OAuthOptions().ClockSkew = TimeSpan.FromSeconds(-1));
    }

    [Fact]
    public void MismatchedIssuerIsLoggedWithTheActualAndExpectedAuthoritiesTheCorrectWayAround()
    {
        CapturingLoggerFactory loggerFactory = new();

        Assert.Throws<OAuthException>(
            () => CreateOAuthClient(loggerFactory: loggerFactory).ValidateAccessToken(
                CreateToken(issuer: "https://attacker.test/"),
                s_authority,
                Guid.NewGuid()));

        string message = Assert.Single(loggerFactory.Messages, m => m.Contains("did not match the expected", StringComparison.Ordinal));

        Assert.Contains(
            "issuer https://attacker.test/ did not match the expected https://authority.test/",
            message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("transition:generic")]
    [InlineData("REF:scopeReference")]
    public void InvalidScopeIsLoggedWithBothAcceptedScopeForms(string? scope)
    {
        CapturingLoggerFactory loggerFactory = new();
        Guid correlationId = Guid.NewGuid();

        Assert.Throws<OAuthException>(
            () => CreateOAuthClient(loggerFactory: loggerFactory).ValidateAccessToken(
                CreateToken(scope: scope),
                s_authority,
                correlationId));

        Assert.Equal(
            $"OAuth login access token scope did not contain atproto or begin with ref:, correlation {correlationId}",
            Assert.Single(loggerFactory.Messages));
    }

    private sealed class CapturingLoggerFactory : ILoggerFactory
    {
        public List<string> Messages { get; } = [];

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new CapturingLogger(Messages);

        public void Dispose()
        {
        }

        private sealed class CapturingLogger(List<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);

                messages.Add(formatter(state, exception));
            }
        }
    }
}
