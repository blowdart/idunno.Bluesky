// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Repo;
using idunno.AtProto.Space;
using idunno.Bluesky;
using idunno.Bluesky.AspNet.Authentication;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Samples.AspNetCalendar.Test;

public partial class CalendarTests
{
    private static readonly Did s_owner = new("did:plc:ewvi7nxzyoun6zhxrhs64oiz");
    private static readonly Did s_member = new("did:plc:ragtjsm2j2vknwkz3zp4oxrd");

    [Theory]
    [InlineData(CalendarRole.None, false, false)]
    [InlineData(CalendarRole.Viewer, true, false)]
    [InlineData(CalendarRole.Editor, true, true)]
    public async Task BrowserAndPdsDecisionsUseTheSameLiveGrants(CalendarRole role, bool read, bool write)
    {
        using StoreFixture fixture = new();
        await fixture.Grants.SetRoleAsync(
            actor: s_owner,
            account: s_member,
            role: role,
            cancellationToken: TestContext.Current.CancellationToken);
        ClaimsPrincipal principal = Principal(s_member);
        Assert.Equal(read, await Authorize(fixture.Grants, principal, CalendarRole.Viewer));
        Assert.Equal(write, await Authorize(fixture.Grants, principal, CalendarRole.Editor));
        Assert.False(await Authorize(fixture.Grants, principal, CalendarRole.Owner));
        ManagedSpaceAccess access = fixture.Grants.GetAccess(fixture.Settings.Space, s_member);
        Assert.Equal(read, access.Read);
        Assert.Equal(write, access.Write);

        await fixture.Grants.SetRoleAsync(
            actor: s_owner,
            account: s_member,
            role: CalendarRole.None,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(await Authorize(fixture.Grants, principal, CalendarRole.Viewer));
        Assert.False(fixture.Grants.GetAccess(fixture.Settings.Space, s_member).Read);
    }

    [Fact]
    public async Task AccessIsBoundToOneSpaceAndAnExplicitAccount()
    {
        using StoreFixture fixture = new();
        await fixture.Grants.SetRoleAsync(
            actor: s_owner,
            account: s_member,
            role: CalendarRole.Editor,
            cancellationToken: TestContext.Current.CancellationToken);
        SpaceAtUri otherSpace = new(s_owner, fixture.Settings.Space.SpaceType, "another");
        Assert.False(fixture.Grants.GetAccess(otherSpace, s_owner).Read);
        Assert.False(fixture.Grants.GetAccess(otherSpace, s_member).Write);
        Assert.False(fixture.Grants.GetAccess(fixture.Settings.Space, null).Read);
        Assert.False(fixture.Grants.GetAccess(fixture.Settings.Space, new Did("did:web:unlisted.example")).Read);
        Assert.False(await Authorize(fixture.Grants, new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AtProtoClaims.Did, s_owner.Value)])), CalendarRole.Owner));
        Assert.True(await Authorize(fixture.Grants, Principal(s_owner), CalendarRole.Owner));
        Assert.True(fixture.Grants.GetAccess(fixture.Settings.Space, s_owner).Write);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task NonOwnersCannotGrantAccessAndTheOwnerCannotBeRevoked(bool actorIsOwner, bool targetIsOwner)
    {
        using StoreFixture fixture = new();
        Assert.False(await fixture.Grants.SetRoleAsync(
            actor: actorIsOwner ? s_owner : s_member,
            account: targetIsOwner ? s_owner : s_member,
            role: CalendarRole.None,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(CalendarRole.Owner, fixture.Grants.GetRole(s_owner));
        Assert.Empty(fixture.Grants.Grants);
        Assert.False(File.Exists(fixture.Settings.GrantsPath));
    }

    [Fact]
    public async Task GrantsSurviveReloadAndFailedPersistenceDoesNotPublishChanges()
    {
        using StoreFixture fixture = new();
        await fixture.Grants.SetRoleAsync(
            actor: s_owner,
            account: s_member,
            role: CalendarRole.Viewer,
            cancellationToken: TestContext.Current.CancellationToken);
        using CalendarGrantStore reloaded = new(fixture.Settings);
        Assert.Equal(CalendarRole.Viewer, reloaded.GetRole(s_member));

        File.Delete(fixture.Settings.GrantsPath);
        Directory.CreateDirectory(fixture.Settings.GrantsPath);
        Exception? failure = await Record.ExceptionAsync(() => fixture.Grants.SetRoleAsync(
            actor: s_owner,
            account: s_member,
            role: CalendarRole.Editor,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal(CalendarRole.Viewer, fixture.Grants.GetRole(s_member));
        Assert.Empty(Directory.GetFiles(fixture.DirectoryPath, "*.tmp"));
    }

    [Fact]
    public void InvalidExistingStorageIsNotTreatedAsAnEmptyGrantFile()
    {
        using StoreFixture fixture = new();
        Directory.CreateDirectory(fixture.Settings.GrantsPath);
        Assert.Throws<UnauthorizedAccessException>(() => new CalendarGrantStore(fixture.Settings));
    }

    [Fact]
    public void CalendarSerializationPreservesOtherApplicationsFieldsAndAcceptsCanonicalKeyOrder()
    {
        const string value = """
            {"name":"Original","$type":"community.lexicon.calendar.event",
             "createdAt":"2026-01-02T03:04:05Z","description":"Keep this","status":"planned"}
            """;
        string envelope = $$"""
            {"uri":"at:space/{{s_owner}}/community.lexicon.calendar.collection/team/{{s_member}}/community.lexicon.calendar.event/3m22222222222",
             "cid":"bafyreie5cvv4hro5oz3x5i5m5agzojwzwczl7ddsxv2gm7vby7i2dqu2yi","value":{{value}}}
            """;
        AtProtoRepositoryRecord<CalendarEvent> record = Assert.IsType<AtProtoRepositoryRecord<CalendarEvent>>(
            JsonSerializer.Deserialize<AtProtoRepositoryRecord<CalendarEvent>>(envelope, CalendarService.RecordOptions));
        CalendarEvent original = Assert.IsType<CalendarEvent>(record.Value);
        Assert.Null(original.StartsAt);
        CalendarEvent edited = original with { Name = "Changed" };
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(edited, CalendarService.RecordOptions));
        Assert.Equal("community.lexicon.calendar.event", document.RootElement.GetProperty("$type").GetString());
        Assert.Equal("Keep this", document.RootElement.GetProperty("description").GetString());
        Assert.Equal("planned", document.RootElement.GetProperty("status").GetString());
        Assert.Equal(original.CreatedAt, document.RootElement.GetProperty("createdAt").GetDateTimeOffset());
        Assert.Equal("Original", original.Name);
    }

    [Fact]
    public void CalendarEntryDisplaysOnlyVerifiedHandlesAndFallsBackToTheAuthorDid()
    {
        using StoreFixture fixture = new();
        CalendarEvent value = new("Planning", DateTimeOffset.Parse("2026-01-02T03:04:05Z"), null);
        CalendarEntry entry = new(fixture.Settings.Space, s_member, new RecordKey("3m22222222222"), value);

        Assert.Equal(s_member.Value, entry.AuthorDisplay);
        Assert.Equal("@calendar.example", (entry with { AuthorHandle = new Handle("calendar.example") }).AuthorDisplay);
        Assert.Equal(s_member.Value, (entry with { AuthorHandle = Handle.Invalid }).AuthorDisplay);
    }

    [Theory]
    [InlineData("team", "did:plc:ragtjsm2j2vknwkz3zp4oxrd", "entry-a",
        "at:space/did:plc:ewvi7nxzyoun6zhxrhs64oiz/community.lexicon.calendar.collection/team/did:plc:ragtjsm2j2vknwkz3zp4oxrd/community.lexicon.calendar.event/entry-a")]
    [InlineData("other", "did:plc:ewvi7nxzyoun6zhxrhs64oiz", "entry-b",
        "at:space/did:plc:ewvi7nxzyoun6zhxrhs64oiz/community.lexicon.calendar.collection/other/did:plc:ewvi7nxzyoun6zhxrhs64oiz/community.lexicon.calendar.event/entry-b")]
    public void CalendarEntryUriUsesTheSpaceAuthorityAuthorAndRecordKey(
        string spaceKey,
        string author,
        string recordKey,
        string expectedUri)
    {
        SpaceAtUri space = new(s_owner, new Nsid("community.lexicon.calendar.collection"), spaceKey);
        CalendarEvent value = new("Planning", DateTimeOffset.Parse("2026-01-02T03:04:05Z"), null);
        CalendarEntry entry = new(space, new Did(author), new RecordKey(recordKey), value);

        Assert.Equal(expectedUri, entry.Uri.ToString());
    }

    [Fact]
    public async Task CreatingAnEventWorksWhenThePdsDoesNotKnowTheCalendarLexicon()
    {
        using StoreFixture fixture = new();
        CalendarWritePds pds = new();
        using BlueskyAgent agent = new(pds, new BlueskyAgentOptions { EnableBackgroundTokenRefresh = false });
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            $$"""{"sub":"{{s_owner}}","exp":4102444800}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        agent.Credentials = new AccessCredentials(
            service: new Uri("https://pds.example"),
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: $"eyJhbGciOiJub25lIn0.{payload}.",
            refreshToken: "test-refresh",
            did: s_owner);
        using DidHandleCache didHandleResolver = new();
        CalendarService calendar = new(agent, fixture.Settings, fixture.Grants, TimeProvider.System, didHandleResolver);

        await calendar.CreateAsync("Planning", DateTimeOffset.Parse("2026-12-01T10:00:00Z"), TestContext.Current.CancellationToken);

        JsonElement request = Assert.IsType<JsonElement>(pds.Request);
        Assert.False(request.TryGetProperty("validate", out _));
        Assert.Equal("community.lexicon.calendar.event", request.GetProperty("record").GetProperty("$type").GetString());
        Assert.Equal("Planning", request.GetProperty("record").GetProperty("name").GetString());
    }

    [Fact]
    public async Task PublicMetadataMatchesTheConfiguredManagingApplicationAndOAuthClient()
    {
        await using SampleFactory factory = new();
        using HttpClient browser = factory.CreateBrowser();
        using HttpResponseMessage didResponse = await browser.GetAsync("/.well-known/did.json", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, didResponse.StatusCode);
        using JsonDocument did = JsonDocument.Parse(await didResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("did:web:calendar.example", did.RootElement.GetProperty("id").GetString());
        JsonElement service = Assert.Single(did.RootElement.GetProperty("service").EnumerateArray());
        Assert.Equal("did:web:calendar.example#calendar-manager", service.GetProperty("id").GetString());
        Assert.Equal("https://calendar.example", service.GetProperty("serviceEndpoint").GetString());
        using HttpResponseMessage metadataResponse = await browser.GetAsync("/oauth-client-metadata.json", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);
        using JsonDocument metadata = JsonDocument.Parse(await metadataResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("https://calendar.example/oauth-client-metadata.json", metadata.RootElement.GetProperty("client_id").GetString());
        Assert.Equal("https://calendar.example/Bluesky/Callback",
            Assert.Single(metadata.RootElement.GetProperty("redirect_uris").EnumerateArray()).GetString());
        Assert.Equal("private_key_jwt", metadata.RootElement.GetProperty("token_endpoint_auth_method").GetString());
        Assert.True(didResponse.Headers.CacheControl?.NoStore);

        using HttpRequestMessage unsigned = new(HttpMethod.Get,
            $"/xrpc/com.atproto.managedspace.checkAccess?space={Uri.EscapeDataString(factory.Settings.Space.ToString())}&repo={s_member}");
        unsigned.Headers.Add("X-Test-Did", s_owner.Value);
        using HttpResponseMessage rejected = await browser.SendAsync(unsigned, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
    }

    [Theory]
    [InlineData("Create")]
    [InlineData("Update")]
    [InlineData("Delete")]
    public async Task ViewerCannotForgeAnyWriteHandler(string handler)
    {
        await using SampleFactory factory = new();
        await factory.Grants.SetRoleAsync(
            actor: s_owner,
            account: s_member,
            role: CalendarRole.Viewer,
            cancellationToken: TestContext.Current.CancellationToken);
        using HttpClient browser = factory.CreateBrowser(s_member);
        string page = await browser.GetStringAsync("/Bluesky/Logout", TestContext.Current.CancellationToken);
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = AntiforgeryToken(page),
            ["Input.Name"] = "Forged",
            ["Input.StartsAt"] = "2026-01-02T03:04:05Z",
            ["recordKey"] = "3m22222222222"
        });
        using HttpResponseMessage response = await browser.PostAsync($"/Calendar?handler={handler}", form, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/Denied", response.Headers.Location?.AbsolutePath);
        using HttpResponseMessage administration = await browser.GetAsync("/Members", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, administration.StatusCode);
        Assert.Equal("/Denied", administration.Headers.Location?.AbsolutePath);
    }

    [Theory]
    [InlineData("/Calendar")]
    [InlineData("/Members")]
    [InlineData("/Setup")]
    public async Task AnUnlistedAccountSeesAnHtmlAccessDeniedPage(string path)
    {
        await using SampleFactory factory = new();
        using HttpClient browser = factory.CreateBrowser(s_member);

        using HttpResponseMessage response = await browser.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Uri location = Assert.IsType<Uri>(response.Headers.Location);
        Assert.Equal("/Denied", location.AbsolutePath);
        using HttpResponseMessage denied = await browser.GetAsync(location, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("text/html", denied.Content.Headers.ContentType?.MediaType);
        Assert.Null(denied.Content.Headers.ContentDisposition);
        string page = await denied.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("Access denied", page, StringComparison.Ordinal);
        Assert.Contains("does not have the required calendar role", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OwnerRoleChangesRequireAntiforgeryAndPersistBeforeSuccess()
    {
        await using SampleFactory factory = new();
        using HttpClient browser = factory.CreateBrowser(s_owner);
        string page = await browser.GetStringAsync("/Members", TestContext.Current.CancellationToken);
        Dictionary<string, string> fields = new()
        {
            ["Account"] = s_member.Value,
            ["Role"] = nameof(CalendarRole.Editor)
        };
        using FormUrlEncodedContent unsigned = new(fields);
        using HttpResponseMessage rejected = await browser.PostAsync("/Members", unsigned, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal(CalendarRole.None, factory.Grants.GetRole(s_member));

        fields["__RequestVerificationToken"] = AntiforgeryToken(page);
        using FormUrlEncodedContent signed = new(fields);
        using HttpResponseMessage accepted = await browser.PostAsync("/Members", signed, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Redirect, accepted.StatusCode);
        using CalendarGrantStore reloaded = new(factory.Settings);
        Assert.Equal(CalendarRole.Editor, reloaded.GetRole(s_member));
    }

    /// <summary>Builds a principal carrying an account DID but no cached role claims.</summary>
    private static ClaimsPrincipal Principal(Did did) =>
        new(new ClaimsIdentity([new Claim(AtProtoClaims.Did, did.Value)], "CalendarTest"));

    /// <summary>Exercises the real authorization handler using an existing principal and current grants.</summary>
    private static async Task<bool> Authorize(CalendarGrantStore grants, ClaimsPrincipal principal, CalendarRole minimum)
    {
        CalendarRequirement requirement = new(minimum);
        AuthorizationHandlerContext context = new([requirement], principal, null);
        await new CalendarAuthorizationHandler(grants).HandleAsync(context);
        return context.HasSucceeded;
    }

    /// <summary>Extracts the actual Razor-generated token, preserving the browser's antiforgery cookie.</summary>
    private static string AntiforgeryToken(string page)
    {
        string token = WebUtility.HtmlDecode(AntiforgeryInput().Match(page).Groups[1].Value);
        Assert.NotEmpty(token);
        return token;
    }

    [GeneratedRegex("name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex AntiforgeryInput();

    /// <summary>Simulates a PDS that rejects strict validation for an unknown event lexicon.</summary>
    private sealed class CalendarWritePds : IHttpClientFactory
    {
        public JsonElement? Request { get; private set; }

        public HttpClient CreateClient(string name) => new(new Handler(this));

        private sealed class Handler(CalendarWritePds pds) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Assert.Equal("/xrpc/com.atproto.space.createRecord", request.RequestUri!.AbsolutePath);
                using JsonDocument document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                pds.Request = document.RootElement.Clone();
                if (document.RootElement.TryGetProperty("validate", out JsonElement validate) && validate.GetBoolean())
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent(
                            """{"error":"InvalidRequest","message":"Unknown lexicon type: community.lexicon.calendar.event"}""",
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                string uri = $"{document.RootElement.GetProperty("space").GetString()}/{document.RootElement.GetProperty("repo").GetString()}/" +
                    $"{document.RootElement.GetProperty("collection").GetString()}/{document.RootElement.GetProperty("rkey").GetString()}";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        $$"""{"uri":"{{uri}}","cid":"bafyreie5cvv4hro5oz3x5i5m5agzojwzwczl7ddsxv2gm7vby7i2dqu2yi","validationStatus":"unknown"}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }
        }
    }

    /// <summary>Isolates one grant store in disposable private storage.</summary>
    private sealed class StoreFixture : IDisposable
    {
        public StoreFixture()
        {
            DirectoryPath = Directory.CreateTempSubdirectory("idunno-calendar-").FullName;
            Settings = new(s_owner, new Uri("https://calendar.example"), Path.Join(DirectoryPath, "grants.json"));
            Grants = new(Settings);
        }

        public string DirectoryPath { get; }
        public CalendarSettings Settings { get; }
        public CalendarGrantStore Grants { get; }

        public void Dispose()
        {
            Grants.Dispose();
            Directory.Delete(DirectoryPath, recursive: true);
        }
    }

    /// <summary>Hosts the real sample with a temporary OAuth signing key and test-only browser identities.</summary>
    private sealed class SampleFactory : WebApplicationFactory<CalendarSettings>
    {
        private readonly string _directory = Directory.CreateTempSubdirectory("idunno-calendar-web-").FullName;

        public CalendarSettings Settings => Services.GetRequiredService<CalendarSettings>();
        public CalendarGrantStore Grants => Services.GetRequiredService<CalendarGrantStore>();

        public HttpClient CreateBrowser(Did? did = null)
        {
            HttpClient browser = CreateClient(new() { BaseAddress = new Uri("https://calendar.example"), AllowAutoRedirect = false });
            if (did is not null)
            {
                browser.DefaultRequestHeaders.Add("X-Test-Did", did.Value);
            }

            return browser;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            string keyPath = Path.Join(_directory, "client.pem");
            using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Calendar:OwnerDid"] = s_owner.Value,
                ["Calendar:PublicOrigin"] = "https://calendar.example",
                ["Calendar:GrantsPath"] = Path.Join(_directory, "grants.json"),
                ["BlueskyAgent:OAuthOptions:ClientSigningKeyPath"] = keyPath,
                ["BlueskyAgent:OAuthOptions:ClientSigningKeyId"] = "test-key"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<BlueskyAgent>();
                services.AddScoped(_ => new BlueskyAgent());
                services.AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = "CalendarTest";
                    options.DefaultChallengeScheme = "CalendarTest";
                    options.DefaultForbidScheme = BlueskyAuthenticationDefaults.AuthenticationScheme;
                }).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>("CalendarTest", _ => { });
            });
        }

        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Authenticates test requests without weakening any production sample endpoints.</summary>
    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            string did = Request.Headers["X-Test-Did"].ToString();
            return Task.FromResult(string.IsNullOrEmpty(did)
                ? AuthenticateResult.NoResult()
                : AuthenticateResult.Success(new AuthenticationTicket(Principal(new Did(did)), Scheme.Name)));
        }
    }
}
