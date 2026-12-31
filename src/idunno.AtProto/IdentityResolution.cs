// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.DidPlcDirectory;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.AtProto;

/// <summary>
/// Resolves and verifies AT Protocol identities, resolving handles, DIDs, DID documents and personal data servers.
/// </summary>
/// <remarks>
/// <para>When a method receives an <see cref="HttpClient"/>, it uses that client as supplied and adds no SSRF
/// protection. Depending on the method, requests can go to a handle host or the configured DID directory. The
/// handler must check resolved IP addresses at connection time and reject loopback, link-local and private
/// addresses, including cloud metadata endpoints. Use a client from an <see cref="IHttpClientFactory"/>
/// registered with
/// <see cref="ServiceCollectionExtensions.AddAtProtoHttpClient(Microsoft.Extensions.DependencyInjection.IServiceCollection)"/>
/// or provide equivalent checks in a custom handler.</para>
/// <para>Use a dedicated client that does not send credentials or cookies, and disable automatic redirects on its
/// handler. Handle resolution follows a limited number of HTTPS redirects itself.</para>
/// </remarks>
public static class IdentityResolution
{
    /// <summary>
    /// Resolves a handle (domain name) to a DID.
    /// </summary>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="handle"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumWellKnownResponseSize"/> is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target the
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static Task<Did?> ResolveHandleAsync(
        string handle,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default) =>
        ResolveHandleAsync(
            handle: handle,
            maximumHandleResolutionRedirects: AtProtoServer.DefaultMaximumHandleResolutionRedirects,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken);

    /// <summary>
    /// Resolves a handle to a DID, allowing a limited number of HTTPS redirects in the well-known lookup.
    /// </summary>
    /// <param name="maximumHandleResolutionRedirects">The maximum number of redirects to follow. Zero disables redirects.</param>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="httpClient">An optional client that blocks non-public destinations at connection time and does not send credentials or cookies or follow redirects automatically.</param>
    /// <param name="timeout">An optional HTTP request timeout when no client is supplied.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from the well-known response.</param>
    /// <param name="restrictHandleResolutionRedirectsToSameOrigin">
    /// <see langword="true"/> to follow only redirects whose scheme, host and port match the handle's <c>https://</c> origin;
    /// <see langword="false"/> to also follow redirects to other HTTPS hosts.
    /// </param>
    /// <param name="cancellationToken">A token that can cancel the lookup.</param>
    /// <returns>A task whose result is the resolved DID, or <see langword="null"/> if resolution fails.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the handle is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when the handle is empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the redirect limit is negative or the response size is not positive.</exception>
    /// <remarks>
    /// <para>A redirect from HTTPS to any other scheme is always rejected.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Preserves existing overloads while allowing an explicit redirect limit.")]
    public static async Task<Did?> ResolveHandleAsync(
        int maximumHandleResolutionRedirects,
        string handle,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        bool restrictHandleResolutionRedirectsToSameOrigin = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handle);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWellKnownResponseSize);

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(IdentityResolution));

        Logger.ResolveHandleCalled(logger, handle);

        using (HttpClientLease lease = new(httpClient, timeout))
        {
            Did? result = await AtProtoServer.ResolveHandle(
                handle: new Handle(handle),
                httpClient: lease.Client,
                maximumHandleResolutionRedirects: maximumHandleResolutionRedirects,
                loggerFactory: loggerFactory,
                maximumWellKnownResponseSize: maximumWellKnownResponseSize,
                restrictHandleResolutionRedirectsToSameOrigin: restrictHandleResolutionRedirectsToSameOrigin,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            if (result is null)
            {
                Logger.CouldNotResolveHandleToDid(logger, handle);
            }
            else
            {
                Logger.ResolveHandleToDid(logger, handle, result);
            }

            return result;
        }
    }

    /// <summary>
    /// Resolves a handle (domain name) to a DID.
    /// </summary>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumWellKnownResponseSize"/> is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target the
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<Did?> ResolveHandleAsync(
        Handle handle,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return await ResolveHandleAsync(
            handle: handle.ToString(),
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies that <paramref name="handle"/> and <paramref name="did"/> resolve to each other.
    /// </summary>
    /// <param name="handle">The <see cref="Handle"/> to verify.</param>
    /// <param name="did">The <see cref="Did"/> the <paramref name="handle"/> is claimed to belong to.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>
    /// The task object representing the asynchronous operation, whose result is <see langword="true"/> if <paramref name="handle"/>
    /// and <paramref name="did"/> resolve to each other, otherwise <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> or <paramref name="did"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   A <see cref="Handle"/> and a <see cref="Did"/> are controlled by different parties, so neither on its own establishes
    ///   that they belong together. The handle owner declares a <see cref="Did"/> through DNS or <c>/.well-known/atproto-did</c>,
    ///   and the <see cref="Did"/> owner declares a handle through the <c>alsoKnownAs</c> entries of the <see cref="DidDocument"/>.
    ///   Only when both directions agree is the pairing trustworthy.
    /// </para>
    /// <para>
    ///   Following the <see href="https://atproto.com/specs/did">AT Protocol DID specification</see>, only the first valid handle
    ///   in the document's <c>alsoKnownAs</c> entries is the handle the <see cref="Did"/> claims. If <paramref name="handle"/> is
    ///   listed after it, verification fails.
    /// </para>
    /// <para>
    ///   Verify before treating a <see cref="Handle"/> as identifying the holder of a <see cref="Did"/>. Anyone can put any handle
    ///   in a <see cref="DidDocument"/> they control, or point a handle they own at someone else's <see cref="Did"/>, so an
    ///   unverified handle proves nothing.
    /// </para>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target the
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    public static async Task<bool> VerifyHandleAsync(
        Handle handle,
        Did did,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(did);

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(IdentityResolution));

        Logger.VerifyHandleCalled(logger, handle, did);

        DidDocument? didDocument = await ResolveDidDocumentAsync(
            did: did,
            plcDirectory: plcDirectory,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // Only the handle the document claims counts. A handle listed after it is ignored, as the AT Protocol DID specification
        // (https://atproto.com/specs/did) requires, so a document cannot be verified against a handle it does not present as its own.
        if (didDocument is null || ClaimedHandle(didDocument) != handle)
        {
            Logger.HandleNotDeclaredByDidDocument(logger, handle, did);
            return false;
        }

        Did? resolvedDid = await ResolveHandleAsync(
            handle: handle,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (resolvedDid is null || resolvedDid != did)
        {
            Logger.HandleDidNotResolveToDid(logger, handle, did, resolvedDid);
            return false;
        }

        Logger.HandleVerified(logger, handle, did);

        return true;
    }

    /// <summary>
    /// Resolves the <see cref="Handle"/> for the specified <paramref name="did"/>, verifying that the handle resolves back to it.
    /// </summary>
    /// <param name="did">The <see cref="Did"/> to resolve the <see cref="Handle"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>
    /// The task object representing the asynchronous operation, whose result is the verified <see cref="Handle"/> for the
    /// <paramref name="did"/>, or <see cref="Handle.Invalid"/> if the handle it claims does not resolve back to it.
    /// </returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="did"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   The handles in a <see cref="DidDocument"/> are declared by whoever controls the <see cref="Did"/>, so a handle is only
    ///   meaningful once it has been resolved back to the <see cref="Did"/> which claims it. Following the
    ///   <see href="https://atproto.com/specs/did">AT Protocol DID specification</see>, only the first valid handle in the
    ///   document's <c>alsoKnownAs</c> entries is the claimed handle. Any other handles are ignored, and if the claimed handle
    ///   does not resolve back to <paramref name="did"/> the result is <see cref="Handle.Invalid"/>.
    /// </para>
    /// <para>
    ///   Use <see cref="Handle.IsValid"/> on the result, or compare it to <see cref="Handle.Invalid"/>, before displaying
    ///   it or treating it as identifying the holder of <paramref name="did"/>.
    /// </para>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target the
    ///   claimed handle's host or a configured directory. It must enforce SSRF protection at connection time and must
    ///   not follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    public static async Task<Handle> ResolveVerifiedHandleAsync(
        Did did,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(did);

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(IdentityResolution));

        Logger.ResolveVerifiedHandleCalled(logger, did);

        DidDocument? didDocument = await ResolveDidDocumentAsync(
            did: did,
            plcDirectory: plcDirectory,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (didDocument is null)
        {
            return Handle.Invalid;
        }

        // Only the claimed handle is resolved. Trying every handle in the document would let whoever controls it choose which
        // of several handles is shown, and would make a request to a host of their choosing for each one.
        Handle? claimedHandle = ClaimedHandle(didDocument);

        if (claimedHandle is null)
        {
            return Handle.Invalid;
        }

        Did? resolvedDid = await ResolveHandleAsync(
            handle: claimedHandle,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (resolvedDid is null || resolvedDid != did)
        {
            Logger.HandleDidNotResolveToDid(logger, claimedHandle, did, resolvedDid);
            return Handle.Invalid;
        }

        Logger.HandleVerified(logger, claimedHandle, did);

        return claimedHandle;
    }

    /// <summary>
    /// Gets the handle claimed by the <c>alsoKnownAs</c> entries of the specified <paramref name="didDocument"/>.
    /// </summary>
    /// <param name="didDocument">The <see cref="DidDocument"/> to read the claimed handle from.</param>
    /// <returns>The handle claimed by <paramref name="didDocument"/>, or <see langword="null"/> if it does not claim one.</returns>
    /// <remarks>
    /// <para>
    ///   The <see href="https://atproto.com/specs/did">AT Protocol DID specification</see> says the first syntactically valid
    ///   handle in <c>alsoKnownAs</c> is the claimed handle, even if it fails to resolve bidirectionally, and that any other
    ///   handles should be ignored. Entries which are not <c>at://</c> URIs, or whose authority is not a valid handle, are skipped.
    ///   A DID document is supplied by whoever controls the DID, so its contents are untrusted.
    /// </para>
    /// </remarks>
    private static Handle? ClaimedHandle(DidDocument didDocument)
    {
        const string atUriPrefix = "at://";

        if (didDocument.AlsoKnownAs is null)
        {
            return null;
        }

        foreach (string alsoKnownAs in didDocument.AlsoKnownAs)
        {
            if (alsoKnownAs is null || !alsoKnownAs.StartsWith(atUriPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            string candidate = alsoKnownAs[atUriPrefix.Length..];

            // An at:// URI may carry a path, query or fragment, none of which are part of the handle.
            int end = candidate.IndexOfAny(['/', '?', '#']);

            if (end >= 0)
            {
                candidate = candidate[..end];
            }

            if (Handle.TryParse(candidate, out Handle? handle) && handle is not null && handle.IsValid)
            {
                return handle;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves the <see cref="DidDocument"/> for the specified <paramref name="did"/>.
    /// </summary>
    /// <param name="did">The <see cref="Did"/> to resolve the <see cref="DidDocument"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="did"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target a
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<DidDocument?> ResolveDidDocumentAsync(
        Did did,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(did);

        plcDirectory ??= DirectoryAgent.s_defaultDirectoryServer;

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(IdentityResolution));

        Logger.ResolveDidDocumentCalled(logger, did);

        DidDocument? didDocument = null;

        using (HttpClientLease lease = new(httpClient, timeout))
        {
            AtProtoHttpResult<DidDocument> didDocumentResolutionResult = await
                DirectoryServer.ResolveDidDocument(
                    did: did,
                    directory: plcDirectory,
                    httpClient: lease.Client,
                    loggerFactory: loggerFactory,
                    maximumResponseSize: maximumResponseSize,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

            if (didDocumentResolutionResult.Succeeded)
            {
                didDocument = didDocumentResolutionResult.Result;
            }
            else
            {
                Logger.ResolveDidDocumentFailed(logger, did, didDocumentResolutionResult.StatusCode);
            }
        }

        return didDocument;
    }

    /// <summary>
    /// Resolves the <see cref="DidDocument"/> for the specified <paramref name="handle"/>.
    /// </summary>
    /// <param name="handle">The <see cref="Handle"/> to resolve the <see cref="DidDocument"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response when resolving the handle.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="handle"/> could not be resolved to a <see cref="Did"/>.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target the
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<DidDocument?> ResolveDidDocumentAsync(
        Handle handle,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);

        plcDirectory ??= DirectoryAgent.s_defaultDirectoryServer;

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(IdentityResolution));

        Did? did = await ResolveHandleAsync(
            handle: handle,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false) ?? throw new ArgumentException("Could not resolve handle to DID.", nameof(handle));

        Logger.ResolveDidDocumentCalled(logger, did);

        DidDocument? didDocument = null;

        using (HttpClientLease lease = new(httpClient, timeout))
        {
            AtProtoHttpResult<DidDocument> didDocumentResolutionResult = await
                DirectoryServer.ResolveDidDocument(
                    did: did,
                    directory: plcDirectory,
                    httpClient: lease.Client,
                    loggerFactory: loggerFactory,
                    maximumResponseSize: maximumResponseSize,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

            if (didDocumentResolutionResult.Succeeded)
            {
                didDocument = didDocumentResolutionResult.Result;
            }
            else
            {
                Logger.ResolveDidDocumentFailed(logger, did, didDocumentResolutionResult.StatusCode);
            }
        }

        return didDocument;
    }

    /// <summary>
    /// Resolves the <see cref="DidDocument"/> for the specified <paramref name="atIdentifier"/>.
    /// </summary>
    /// <param name="atIdentifier">The AtIdentifier to resolve the <see cref="DidDocument"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response when resolving a handle.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="atIdentifier"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="atIdentifier"/> is empty, or could not be resolved to a <see cref="Did"/> or a <see cref="Handle"/>.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target a
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<DidDocument?> ResolveDidDocumentAsync(
        string atIdentifier,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(atIdentifier);

        if (AtIdentifier.TryParse(atIdentifier, out AtIdentifier? parsedAtIdentifier) && parsedAtIdentifier is not null)
        {
            if (parsedAtIdentifier is Did did)
            {
                return await ResolveDidDocumentAsync(
                    did: did,
                    plcDirectory: plcDirectory,
                    loggerFactory: loggerFactory,
                    httpClient: httpClient,
                    timeout: timeout,
                    maximumResponseSize: maximumResponseSize,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else if (parsedAtIdentifier is Handle handle)
            {
                return await ResolveDidDocumentAsync(
                    handle: handle,
                    plcDirectory: plcDirectory,
                    loggerFactory: loggerFactory,
                    httpClient: httpClient,
                    timeout: timeout,
                    maximumResponseSize: maximumResponseSize,
                    maximumWellKnownResponseSize: maximumWellKnownResponseSize,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new ArgumentException("AtIdentifier is of an unknown type.", nameof(atIdentifier));
            }
        }
        else
        {
            throw new ArgumentException("Could not parse AtIdentifier.", nameof(atIdentifier));
        }
    }

    /// <summary>
    /// Resolves the Personal Data Server (PDS) <see cref="Uri"/> for the specified <paramref name="did"/>.
    /// </summary>
    /// <param name="did">The <see cref="Did"/> to resolve the PDS <see cref="Uri"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="did"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests to a configured directory.
    ///   It must enforce SSRF protection at connection time and must not follow redirects; these overloads do not
    ///   validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<Uri?> ResolvePdsAsync(
        Did did,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(did);

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(IdentityResolution));

        Logger.ResolvePdsCalled(logger, did);

        Uri? pds = null;

        DidDocument? didDocument = await ResolveDidDocumentAsync(
            did,
            plcDirectory: plcDirectory,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (didDocument is not null && didDocument.Services is not null)
        {
            pds = didDocument.Services.FirstOrDefault(s => DidDocumentIds.Matches(s.Id, didDocument.Id, "atproto_pds"))?.ServiceEndpoint;

            if (pds is not null && !IsSupportedServiceEndpoint(pds))
            {
                Logger.UnsupportedPdsUri(logger, did, pds);
                pds = null;
            }
        }

        if (pds is null)
        {
            Logger.ResolvePdsFailed(logger, did);
        }

        return pds;
    }

    /// <summary>
    /// Resolves the Personal Data Server (PDS) <see cref="Uri"/> for the specified <paramref name="handle"/>.
    /// </summary>
    /// <param name="handle">The <see cref="Handle"/> to resolve the PDS <see cref="Uri"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response when resolving the handle.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="handle"/> could not be resolved to a <see cref="Did"/>.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target the
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<Uri?> ResolvePdsAsync(
        Handle handle,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(handle);

        Did? did = await ResolveHandleAsync(
            handle: handle,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false) ?? throw new ArgumentException("Could not resolve handle to DID.", nameof(handle));

        return await ResolvePdsAsync(
            did,
            plcDirectory: plcDirectory,
            loggerFactory: loggerFactory,
            httpClient: httpClient,
            timeout: timeout,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves the Personal Data Server (PDS) <see cref="Uri"/> for the specified <paramref name="atIdentifier"/>.
    /// </summary>
    /// <param name="atIdentifier">The AT identifier, a <see cref="Did"/> or a <see cref="Handle"/>, to resolve the PDS <see cref="Uri"/> for.</param>
    /// <param name="plcDirectory">An optional <see cref="Uri"/> of the PLC directory server to use. If <see langword="null"/> the default directory server, https://plc.directory, will be used.</param>
    /// <param name="loggerFactory">An optional <see cref="LoggerFactory"/> to use to create a logger.</param>
    /// <param name="httpClient">An optional <see cref="HttpClient"/> to use for HTTP requests.</param>
    /// <param name="timeout">An optional timeout for HTTP requests. This only takes effect if <paramref name="httpClient"/> is <see langword="null"/>.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the directory response body.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response when resolving a handle.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="atIdentifier"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="atIdentifier"/> could not be resolved to a <see cref="Did"/> or <see cref="Handle"/>.</exception>
    /// <remarks>
    /// <para>
    ///   When supplied, <paramref name="httpClient"/> performs identity-resolution requests, which may target a
    ///   handle's host or a configured directory. It must enforce SSRF protection at connection time and must not
    ///   follow redirects; these overloads do not validate caller-supplied client behavior.
    /// </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<Uri?> ResolvePdsAsync(
        string atIdentifier,
        Uri? plcDirectory = null,
        ILoggerFactory? loggerFactory = null,
        HttpClient? httpClient = null,
        TimeSpan? timeout = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        int maximumWellKnownResponseSize = AtProtoServer.DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(atIdentifier);

        if (AtIdentifier.TryParse(atIdentifier, out AtIdentifier? parsedAtIdentifier) && parsedAtIdentifier is not null)
        {
            if (parsedAtIdentifier is Did did)
            {
                return await ResolvePdsAsync(
                    did: did,
                    plcDirectory: plcDirectory,
                    loggerFactory: loggerFactory,
                    httpClient: httpClient,
                    timeout: timeout,
                    maximumResponseSize: maximumResponseSize,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else if (parsedAtIdentifier is Handle handle)
            {
                return await ResolvePdsAsync(
                    handle: handle,
                    plcDirectory: plcDirectory,
                    loggerFactory: loggerFactory,
                    httpClient: httpClient,
                    timeout: timeout,
                    maximumResponseSize: maximumResponseSize,
                    maximumWellKnownResponseSize: maximumWellKnownResponseSize,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new ArgumentException("AtIdentifier is of an unknown type.", nameof(atIdentifier));
            }
        }
        else
        {
            throw new ArgumentException("Could not parse AtIdentifier.", nameof(atIdentifier));
        }
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="serviceEndpoint"/> is a service endpoint this library will issue requests to.
    /// </summary>
    /// <param name="serviceEndpoint">The service endpoint to check.</param>
    /// <returns><see langword="true"/> if <paramref name="serviceEndpoint"/> is supported, otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>
    ///   A DID document is served by whoever controls the DID, so the service endpoints it carries are chosen by
    ///   a third party rather than by the calling application. Requests to a PDS carry access credentials, so an
    ///   endpoint which would send those credentials in clear text is rejected rather than used.
    /// </para>
    /// </remarks>
    internal static bool IsSupportedServiceEndpoint(Uri serviceEndpoint)
    {
        if (serviceEndpoint.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // http is only supported against loopback, for testing and development, where a trusted certificate may not exist.
        return serviceEndpoint.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) && serviceEndpoint.IsLoopback;
    }
}