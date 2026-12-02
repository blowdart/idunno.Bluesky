// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.AtProto.AspNet.Spaces;
using idunno.AtProto.Space;
using idunno.Bluesky;
using idunno.Bluesky.AspNet.Authentication;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

using Samples.AspNetCalendar;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Spaces: one configured authority owns the shared calendar. The grant store supplies the same
// live owner/editor/viewer decisions to this web app and to the PDS's managed-access callback.
// For this sample only, grants are kept in a local JSON file and an in-memory snapshot. Separate
// instances do not share changes and can overwrite each other's grants; use a transactional shared
// store, such as a database, with appropriate access controls and auditing in a real application.
builder.Services.AddSingleton(provider => CalendarSettings.Load(provider.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton<CalendarGrantStore>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IDidHandleResolver>(provider => new DidHandleCache(new DidHandleCacheOptions
{
    LoggerFactory = provider.GetRequiredService<ILoggerFactory>(),
    TimeProvider = provider.GetRequiredService<TimeProvider>()
}));

// Use the current request's authenticated agent, not a shared agent signed in as the owner.
// Each writer creates and changes events in their own repository within the shared Space.
builder.Services.AddScoped<CalendarService>();
builder.Services.AddSingleton<IAuthorizationHandler, CalendarAuthorizationHandler>();

builder.Services.Configure<BlueskyAgentOptions>(builder.Configuration.GetSection("BlueskyAgent"));

// Spaces: request OAuth permissions for this exact calendar and its event collection.
// OAuth consent permits the client to act for an account; it does not grant that account a calendar role.
builder.Services.AddOptions<BlueskyAgentOptions>().Configure<CalendarSettings>((options, settings) =>
{
    options.OAuthOptions ??= new();
    options.OAuthOptions.ClientId = settings.ClientId.AbsoluteUri;
    options.OAuthOptions.ReturnUri = new Uri(settings.Origin, "Bluesky/Callback");
    options.OAuthOptions.Scopes =
    [
        "atproto",
        SpaceScopeBuilder.ForSpace(settings.Space)
            .WithCollections(CalendarService.EventCollection)
            .WithActions(SpaceScopeActions.Read | SpaceScopeActions.Create | SpaceScopeActions.Update | SpaceScopeActions.Delete)
            .WithManageOperations(SpaceScopeManageOperations.Create)
            .Build()
    ];
});

// Standard browser authentication: each person signs in through their own PDS using OAuth.
// The metadata endpoint advertises this confidential client's scopes, callback and public signing key.
builder.Services.AddAuthentication(BlueskyAuthenticationDefaults.AuthenticationScheme)
    .AddBluesky(options =>
    {
        options.LoginPath = "/Bluesky/Login";
        options.AccessDeniedPath = "/Denied";
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.Always;
    })
    .AddBlueskyAuthenticationUI();
builder.Services.AddBlueskyOAuthClientMetadata();
builder.Services.AddBlueskyAgentFactory();

// Spaces application authorization: recheck the grant store on every protected request instead
// of caching roles in authentication cookies. The Razor write handlers also require the edit policy.
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(CalendarPolicies.Read, policy => policy.RequireAuthenticatedUser().AddRequirements(new CalendarRequirement(CalendarRole.Viewer)))
    .AddPolicy(CalendarPolicies.Edit, policy => policy.RequireAuthenticatedUser().AddRequirements(new CalendarRequirement(CalendarRole.Editor)))
    .AddPolicy(CalendarPolicies.Manage, policy => policy.RequireAuthenticatedUser().AddRequirements(new CalendarRequirement(CalendarRole.Owner)));

// Spaces protocol authorization: verify the PDS's service token before asking CalendarAccessDecider
// for read/write access. The protocol always gives the Space authority full access, bypassing the decider.
builder.Services.AddManagedSpaceAccess<CalendarAccessDecider>(_ => { });
builder.Services.AddOptions<ManagedSpaceAccessHandlerOptions>()
    .Configure<CalendarSettings>((options, settings) => options.ManagingApp = settings.ManagingApp);

// Standard hosting protection: public discovery and OAuth must use the configured host and HTTPS.
// A local tunnel may terminate TLS, but only a trusted proxy may supply the forwarded scheme.
builder.Services.AddOptions<HostFilteringOptions>().Configure<CalendarSettings>((options, settings) =>
{
    options.AllowedHosts = [settings.Origin.IdnHost, "localhost", "127.0.0.1"];
});
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Only the default loopback proxies are trusted; never clear their allowlists.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});
builder.Services.AddRazorPages();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<CalendarExceptionHandler>();

WebApplication app = builder.Build();
CalendarSettings settings = app.Services.GetRequiredService<CalendarSettings>();

// Keep application grants out of published content. Load them before accepting requests so a
// malformed or unreadable existing file fails startup rather than silently changing membership.
string relativeGrantsPath = Path.GetRelativePath(app.Environment.ContentRootPath, settings.GrantsPath);
if (!Path.IsPathRooted(relativeGrantsPath) &&
    relativeGrantsPath != ".." &&
    !relativeGrantsPath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
{
    throw new InvalidOperationException("Calendar:GrantsPath must be outside the application's content root.");
}

_ = app.Services.GetRequiredService<CalendarGrantStore>();
// The sample loads its OAuth signing key from a local PEM file; real deployments need appropriate
// key protection, rotation and backup practices.
if (string.IsNullOrWhiteSpace(app.Services.GetRequiredService<IOptions<BlueskyAgentOptions>>().Value.OAuthOptions?.ClientSigningKeyPath))
{
    throw new InvalidOperationException("Configure BlueskyAgent:OAuthOptions:ClientSigningKeyPath with a persistent ES256 PEM key.");
}

app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseHttpsRedirection();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next(context);
});
app.UseBlueskyOAuthClientMetadata();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

// Spaces discovery: the managed policy identifies did:web:<host>#calendar-manager.
// PDSes resolve this DID document, find that service and append the checkAccess XRPC path.
// This is the application's identity; it does not replace the authority's or an author's account DID.
app.MapGet("/.well-known/did.json", () => TypedResults.Text(
    $$"""
    {
      "@context": ["https://www.w3.org/ns/did/v1"],
      "id": "{{settings.ManagingApp.Did}}",
      "service": [{
        "id": "{{settings.ManagingApp}}",
        "type": "AtprotoManagedSpace",
        "serviceEndpoint": "{{settings.Origin.AbsoluteUri.TrimEnd('/')}}"
      }]
    }
    """,
    "application/did+ld+json")).AllowAnonymous();

// Spaces callback: no browser cookie is required because the SDK authenticates the PDS's service JWT.
// AllowAnonymous must not be mistaken for permission to skip that protocol-level token verification.
app.MapManagedSpaceCheckAccess().AllowAnonymous();
app.MapStaticAssets().AllowAnonymous();
app.MapRazorPages().WithStaticAssets();
app.Run();
