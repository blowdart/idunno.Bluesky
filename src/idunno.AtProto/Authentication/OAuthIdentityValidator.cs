// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Resolves an OAuth subject through its DID document and protected-resource metadata.
/// </summary>
internal sealed class OAuthIdentityValidator(
    Func<HttpClient, HttpClient> configureClient,
    Func<HttpMessageHandler> createHandler,
    Uri plcDirectory,
    ILoggerFactory loggerFactory,
    int maximumResponseSize,
    int maximumWellKnownResponseSize,
    bool allowInsecureProtocols,
    int maximumHandleResolutionRedirects = AtProtoServer.DefaultMaximumHandleResolutionRedirects,
    bool restrictHandleResolutionRedirectsToSameOrigin = false)
{
    private const string OAuthDiscoveryDocumentEndpoint = "/.well-known/oauth-authorization-server";

    /// <summary>
    /// Resolves an account identifier and verifies a handle against the resulting DID document.
    /// </summary>
    internal async Task<(Did Did, Uri Pds, Uri Authority)> ResolveIdentifier(
        AtIdentifier identifier,
        CancellationToken cancellationToken,
        Uri? expectedPds = null,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validatePds = null,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validateAuthorizationServer = null,
        bool allowInsecureProtocolsForDiscovery = false,
        bool allowLoopback = false)
    {
        using HttpClient transport = new(createHandler());
        using HttpClient client = configureClient(transport);

        Did did = identifier switch
        {
            Did identifierDid => identifierDid,
            Handle handle => await IdentityResolution.ResolveHandleAsync(
                maximumHandleResolutionRedirects: maximumHandleResolutionRedirects,
                handle: handle.Value,
                loggerFactory: loggerFactory,
                httpClient: client,
                maximumWellKnownResponseSize: maximumWellKnownResponseSize,
                restrictHandleResolutionRedirectsToSameOrigin: restrictHandleResolutionRedirectsToSameOrigin,
                cancellationToken: cancellationToken).ConfigureAwait(false)
                ?? throw new OAuthException("Could not resolve the handle to a DID."),
            _ => throw new OAuthException("The account identifier is not a handle or DID.")
        };

        (DidDocument document, Uri pds, Uri authority) = await Resolve(
            did: did,
            client: client,
            expectedPds: expectedPds,
            cancellationToken: cancellationToken,
            validatePds: validatePds,
            validateAuthorizationServer: validateAuthorizationServer,
            allowInsecureProtocolsForDiscovery: allowInsecureProtocolsForDiscovery,
            allowLoopback: allowLoopback).ConfigureAwait(false);

        if (identifier is Handle expectedHandle && GetClaimedHandle(document) != expectedHandle)
        {
            throw new OAuthException("The DID document does not claim the requested handle.");
        }

        return (did, pds, authority);
    }

    /// <summary>
    /// Resolves a subject without trusting a server-supplied PDS or authorization server.
    /// </summary>
    internal async Task<(Uri Pds, Uri Authority)> ResolveSubject(Did did, Uri? expectedPds, CancellationToken cancellationToken)
    {
        using HttpClient transport = new(createHandler());
        using HttpClient client = configureClient(transport);
        (_, Uri pds, Uri authority) = await Resolve(did, client, expectedPds, cancellationToken).ConfigureAwait(false);

        return (pds, authority);
    }

    /// <summary>
    /// Validates an AT Protocol authorization-server issuer identifier.
    /// </summary>
    internal void ValidateIssuer(Uri uri)
    {
        ValidateIssuer(uri, allowInsecureProtocols);
    }

    /// <summary>
    /// Validates an authorization-server issuer identifier against the permitted transport policy.
    /// </summary>
    internal static void ValidateIssuer(Uri uri, bool allowInsecureProtocols)
    {
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttps && !(allowInsecureProtocols && uri.Scheme == Uri.UriSchemeHttp)) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            // AT Protocol OAuth issuers are HTTPS origins without paths; see https://atproto.com/specs/oauth#server-metadata.
            throw new OAuthException("The authorization-server issuer is not a permitted origin.");
        }
    }

    /// <summary>
    /// Gets the RFC 8414 metadata URI for an authorization-server issuer.
    /// </summary>
    internal static Uri GetAuthorizationMetadataUri(Uri issuer)
    {
        string issuerPath = issuer.AbsolutePath.TrimEnd('/');
        string metadataUri = $"{issuer.GetLeftPart(UriPartial.Authority)}{OAuthDiscoveryDocumentEndpoint}{issuerPath}";
        return new Uri(metadataUri, UriKind.Absolute);
    }

    /// <summary>
    /// Gets the RFC 8414 discovery path for an authorization-server issuer.
    /// </summary>
    internal static string GetAuthorizationMetadataPath(Uri issuer) =>
        GetAuthorizationMetadataUri(issuer).AbsolutePath.TrimStart('/');

    /// <summary>
    /// Gets the exact issuer identifier represented by a URI without discarding any path.
    /// </summary>
    internal static string GetIssuerIdentifier(Uri uri) =>
        uri.AbsolutePath == "/" ? uri.GetLeftPart(UriPartial.Authority) : uri.GetLeftPart(UriPartial.Path);

    /// <summary>
    /// Resolves the DID document and checks the account's declared PDS and authorization server.
    /// </summary>
    private async Task<(DidDocument Document, Uri Pds, Uri Authority)> Resolve(
        Did did,
        HttpClient client,
        Uri? expectedPds,
        CancellationToken cancellationToken,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validatePds = null,
        Func<Uri, bool, bool, ILoggerFactory?, CancellationToken, Task<bool>>? validateAuthorizationServer = null,
        bool allowInsecureProtocolsForDiscovery = false,
        bool allowLoopback = false)
    {
        DidDocument document = await IdentityResolution.ResolveDidDocumentAsync(
            did: did,
            plcDirectory: plcDirectory,
            loggerFactory: loggerFactory,
            httpClient: client,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false)
            ?? throw new OAuthException("Could not resolve the account DID document.");

        if (document.Id != did)
        {
            throw new OAuthException("The DID document identifies a different account.");
        }

        string fullServiceId = $"{did}#atproto_pds";
        DidDocService? service = document.Services?.FirstOrDefault(candidate =>
            (string.Equals(candidate.Id, "#atproto_pds", StringComparison.Ordinal) ||
             string.Equals(candidate.Id, fullServiceId, StringComparison.Ordinal)) &&
            string.Equals(candidate.Type, "AtprotoPersonalDataServer", StringComparison.Ordinal));

        Uri pds = service?.ServiceEndpoint ?? throw new OAuthException("The DID document has no PDS service.");
        ValidateOrigin(pds);
        if (expectedPds is not null && expectedPds != pds)
        {
            throw new OAuthException("The account's PDS does not match the expected service.");
        }

        if (validatePds is not null &&
            !await validatePds.Invoke(
                pds,
                allowInsecureProtocolsForDiscovery,
                allowLoopback,
                loggerFactory,
                cancellationToken).ConfigureAwait(false))
        {
            throw new OAuthException($"The discovered PDS {pds} did not pass validation.");
        }

        (DidDocument Document, Uri Pds, Uri Authority) identity;
        try
        {
            using HttpResponseMessage response = await client.GetAsync(
                new Uri(pds, "/.well-known/oauth-protected-resource"),
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);

            if (response.StatusCode != HttpStatusCode.OK ||
                !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            {
                throw new OAuthException("The PDS protected-resource metadata response is invalid.");
            }

            string content = await HttpContentReader.ReadAsString(response.Content, maximumResponseSize, cancellationToken).ConfigureAwait(false)
                ?? throw new OAuthException("The PDS protected-resource metadata exceeds the configured response size.");
            using JsonDocument metadata = JsonDocument.Parse(content);

            if (metadata.RootElement.ValueKind != JsonValueKind.Object ||
                metadata.RootElement.EnumerateObject().Count(property => property.NameEquals("authorization_servers")) != 1 ||
                !metadata.RootElement.TryGetProperty("authorization_servers", out JsonElement servers) ||
                servers.ValueKind != JsonValueKind.Array ||
                servers.GetArrayLength() != 1 ||
                servers[0].ValueKind != JsonValueKind.String ||
                !Uri.TryCreate(servers[0].GetString(), UriKind.Absolute, out Uri? authority))
            {
                throw new OAuthException("The PDS protected-resource metadata has no valid authorization server.");
            }

            ValidateIssuer(authority);
            identity = (document, pds, authority);
        }
        catch (JsonException exception)
        {
            throw new OAuthException("The PDS protected-resource metadata is not valid JSON.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new OAuthException("The PDS protected-resource metadata could not be retrieved.", exception);
        }

        if (validateAuthorizationServer is not null &&
            !await validateAuthorizationServer.Invoke(
                identity.Authority,
                allowInsecureProtocolsForDiscovery,
                allowLoopback,
                loggerFactory,
                cancellationToken).ConfigureAwait(false))
        {
            throw new OAuthException($"The discovered authorization server {identity.Authority} did not pass validation.");
        }

        return identity;
    }

    /// <summary>
    /// Rejects endpoints that are not simple secure origins before the protected transport connects.
    /// </summary>
    internal void ValidateOrigin(Uri uri)
    {
        if (!uri.IsAbsoluteUri ||
            (uri.Scheme != Uri.UriSchemeHttps && !(allowInsecureProtocols && uri.Scheme == Uri.UriSchemeHttp)) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new OAuthException("The discovered OAuth endpoint is not a permitted origin.");
        }
    }

    /// <summary>
    /// Gets the first valid handle claimed by the DID document.
    /// </summary>
    private static Handle? GetClaimedHandle(DidDocument document)
    {
        foreach (string value in document.AlsoKnownAs ?? [])
        {
            if (value is not null &&
                value.StartsWith("at://", StringComparison.Ordinal) &&
                Handle.TryParse(value[5..], out Handle? handle) &&
                handle.IsValid)
            {
                return handle;
            }
        }

        return null;
    }
}
