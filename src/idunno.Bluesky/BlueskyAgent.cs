// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Actor;
using idunno.Bluesky.RichText;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.Bluesky;

/// <summary>
/// An <see cref="AtProtoAgent"/> implementation for sending requests to and receiving responses from a Bluesky service.
/// </summary>
public partial class BlueskyAgent : AtProtoAgent
{
    private readonly ILogger<BlueskyAgent> _logger;

    internal TimeProvider RecordTimeProvider { get; set; } = TimeProvider.System;

    /// <summary>
    /// Gets the account DID required by operations that address the current user's repository.
    /// </summary>
    private Did RequireAccountDid() =>
        Credentials?.Did ?? throw new AuthenticationRequiredException("The credentials do not identify an account.");

    /// <summary>
    /// Creates a new instance of <see cref="BlueskyAgent"/>.
    /// </summary>
    /// <param name="options"><see cref="BlueskyAgentOptions"/> for the use in the creation of this instance of <see cref="BlueskyAgent"/>.</param>
    /// <remarks>
    ///   <para>
    ///     Setting <see cref="HttpClientOptions.CheckCertificateRevocationList"/> to <see langword="false" /> can introduce security vulnerabilities. Only set this value to
    ///     <see langword="false"/> if you are using a debugging proxy which does not support CRLs.
    ///   </para>
    /// </remarks>
    public BlueskyAgent(BlueskyAgentOptions? options = null) : base(
        service: DefaultServiceUris.BlueskyApiUri,
        options: options ?? new BlueskyAgentOptions())
    {
        if (options is not null && options.PublicAppViewUri is not null)
        {
            ReadOnlyServiceUri = options.PublicAppViewUri;
        }

        if (options is not null && options.FacetExtractor is not null)
        {
            FacetExtractor = options.FacetExtractor;
        }
        else
        {
            FacetExtractor = new DefaultFacetExtractor(ResolveHandle);
        }

        DraftMediaRoots = NormaliseDraftMediaRoots(options);

        if (options is not null)
        {
            LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        }
        else
        {
            LoggerFactory = NullLoggerFactory.Instance;
        }

        _logger = LoggerFactory.CreateLogger<BlueskyAgent>();
    }

    /// <summary>
    /// Creates a new instance of <see cref="BlueskyAgent"/> and sets the agent authentication to
    /// a <see cref="DPoPAccessCredentials"/> derived from the <paramref name="principal"/>.
    /// </summary>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> to extract authentication properties from.</param>
    /// <param name="options"><see cref="BlueskyAgentOptions"/> for the use in the creation of this instance of <see cref="BlueskyAgent"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="principal"/> is <see langword="null"/>.</exception>
    /// <remarks>
    ///   <para>
    ///     Setting <see cref="HttpClientOptions.CheckCertificateRevocationList"/> to <see langword="false" /> can introduce security vulnerabilities. Only set this value to
    ///     <see langword="false"/> if you are using a debugging proxy which does not support CRLs.
    ///   </para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Already overloaded with various helpers")]
    public BlueskyAgent(ClaimsPrincipal? principal, BlueskyAgentOptions? options = null) : base(
        principal: principal,
        service: DefaultServiceUris.BlueskyApiUri,
        options: options ?? new BlueskyAgentOptions())
    {
        ArgumentNullException.ThrowIfNull(principal);

        if (options is not null && options.PublicAppViewUri is not null)
        {
            ReadOnlyServiceUri = options.PublicAppViewUri;
        }

        if (options is not null && options.FacetExtractor is not null)
        {
            FacetExtractor = options.FacetExtractor;
        }
        else
        {
            FacetExtractor = new DefaultFacetExtractor(ResolveHandle);
        }

        DraftMediaRoots = NormaliseDraftMediaRoots(options);

        if (options is not null)
        {
            LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        }
        else
        {
            LoggerFactory = NullLoggerFactory.Instance;
        }

        _logger = LoggerFactory.CreateLogger<BlueskyAgent>();
    }

    /// <summary>
    /// Creates a new instance of <see cref="BlueskyAgent"/> and sets the agent authentication to
    /// a <see cref="DPoPAccessCredentials"/> derived from the <paramref name="identity"/>.
    /// </summary>
    /// <param name="identity">The <see cref="ClaimsPrincipal"/> to extract authentication properties from.</param>
    /// <param name="options"><see cref="BlueskyAgentOptions"/> for the use in the creation of this instance of <see cref="BlueskyAgent"/>.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="identity"/> is <see langword="null"/>.</exception>
    /// <remarks>
    ///   <para>
    ///     Setting <see cref="HttpClientOptions.CheckCertificateRevocationList"/> to <see langword="false" /> can introduce security vulnerabilities. Only set this value to
    ///     <see langword="false"/> if you are using a debugging proxy which does not support CRLs.
    ///   </para>
    /// </remarks>

    public BlueskyAgent(ClaimsIdentity identity, BlueskyAgentOptions? options = null) : base(
        identity: identity,
        service: DefaultServiceUris.BlueskyApiUri,
        options: options ?? new BlueskyAgentOptions())
    {
        ArgumentNullException.ThrowIfNull(identity);

        if (options is not null && options.PublicAppViewUri is not null)
        {
            ReadOnlyServiceUri = options.PublicAppViewUri;
        }

        if (options is not null && options.FacetExtractor is not null)
        {
            FacetExtractor = options.FacetExtractor;
        }
        else
        {
            FacetExtractor = new DefaultFacetExtractor(ResolveHandle);
        }

        DraftMediaRoots = NormaliseDraftMediaRoots(options);

        if (options is not null)
        {
            LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        }
        else
        {
            LoggerFactory = NullLoggerFactory.Instance;
        }

        _logger = LoggerFactory.CreateLogger<BlueskyAgent>();
    }

    /// <summary>
    /// Creates a new instance of <see cref="BlueskyAgent"/>
    /// </summary>
    /// <param name="httpClientFactory">The <see cref="IHttpClientFactory"/> to use when creating <see cref="HttpClient"/>s.</param>
    /// <param name="options">Any <see cref="AtProtoAgentOptions"/> to configure this instance with.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="httpClientFactory"/> is <see langword="null"/>.</exception>
    public BlueskyAgent(IHttpClientFactory httpClientFactory, BlueskyAgentOptions? options = null) : base(
        service: DefaultServiceUris.BlueskyApiUri,
        httpClientFactory: httpClientFactory,
        options: options ?? new BlueskyAgentOptions())
    {
        ArgumentNullException.ThrowIfNull(httpClientFactory);

        if (options is not null && options.PublicAppViewUri is not null)
        {
            ReadOnlyServiceUri = options.PublicAppViewUri;
        }

        if (options is not null && options.FacetExtractor is not null)
        {
            FacetExtractor = options.FacetExtractor;
        }
        else
        {
            FacetExtractor = new DefaultFacetExtractor(ResolveHandle);
        }

        DraftMediaRoots = NormaliseDraftMediaRoots(options);

        if (options is not null)
        {
            LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        }
        else
        {
            LoggerFactory = NullLoggerFactory.Instance;
        }

        _logger = LoggerFactory.CreateLogger<BlueskyAgent>();
    }

    /// <summary>
    /// Creates a new instance of <see cref="BlueskyAgent"/> and sets the agent authentication to
    /// a <see cref="DPoPAccessCredentials"/> derived from the <paramref name="principal"/>.
    /// </summary>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> to extract authentication properties from.</param>
    /// <param name="httpClientFactory">The <see cref="IHttpClientFactory"/> to use when creating <see cref="HttpClient"/>s.</param>
    /// <param name="options">Any <see cref="AtProtoAgentOptions"/> to configure this instance with.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="principal"/> or <paramref name="httpClientFactory"/>is <see langword="null"/>.</exception>
    public BlueskyAgent(ClaimsPrincipal principal, IHttpClientFactory httpClientFactory, BlueskyAgentOptions? options = null) : base(
            principal: principal,
            service: DefaultServiceUris.BlueskyApiUri,
            httpClientFactory: httpClientFactory,
            options: options ?? new BlueskyAgentOptions())
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(httpClientFactory);

        if (options is not null && options.PublicAppViewUri is not null)
        {
            ReadOnlyServiceUri = options.PublicAppViewUri;
        }

        if (options is not null && options.FacetExtractor is not null)
        {
            FacetExtractor = options.FacetExtractor;
        }
        else
        {
            FacetExtractor = new DefaultFacetExtractor(ResolveHandle);
        }

        DraftMediaRoots = NormaliseDraftMediaRoots(options);

        if (options is not null)
        {
            LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        }
        else
        {
            LoggerFactory = NullLoggerFactory.Instance;
        }

        _logger = LoggerFactory.CreateLogger<BlueskyAgent>();
    }

    /// <summary>
    /// Creates a new instance of <see cref="BlueskyAgent"/> and sets the agent authentication to
    /// a <see cref="DPoPAccessCredentials"/> derived from the <paramref name="identity"/>.
    /// </summary>
    /// <param name="identity">The <see cref="ClaimsIdentity"/> to extract authentication properties from.</param>
    /// <param name="httpClientFactory">The <see cref="IHttpClientFactory"/> to use when creating <see cref="HttpClient"/>s.</param>
    /// <param name="options">Any <see cref="AtProtoAgentOptions"/> to configure this instance with.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="identity"/> or <paramref name="httpClientFactory"/>is <see langword="null"/>.</exception>
    public BlueskyAgent(ClaimsIdentity identity, IHttpClientFactory httpClientFactory, BlueskyAgentOptions? options = null) : base(
            identity: identity,
            service: DefaultServiceUris.BlueskyApiUri,
            httpClientFactory: httpClientFactory,
            options: options ?? new BlueskyAgentOptions())
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(httpClientFactory);

        if (options is not null && options.PublicAppViewUri is not null)
        {
            ReadOnlyServiceUri = options.PublicAppViewUri;
        }

        if (options is not null && options.FacetExtractor is not null)
        {
            FacetExtractor = options.FacetExtractor;
        }
        else
        {
            FacetExtractor = new DefaultFacetExtractor(ResolveHandle);
        }

        DraftMediaRoots = NormaliseDraftMediaRoots(options);

        if (options is not null)
        {
            LoggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        }
        else
        {
            LoggerFactory = NullLoggerFactory.Instance;
        }

        _logger = LoggerFactory.CreateLogger<BlueskyAgent>();
    }

    /// <summary>
    /// Gets the service uri used to issue read only commands against.
    /// </summary>
    /// <value>
    /// The service used to issue read only commands against.
    /// </value>
    protected Uri ReadOnlyServiceUri { get; init; } = DefaultServiceUris.PublicAppViewUri;

    /// <summary>
    /// Gets the service uri to issue commands against, based on whether the current session is authenticated.
    /// </summary>
    /// <value>The service uri to issue commands against, based on whether the current session is authenticated.</value>
    protected Uri AuthenticatedOrUnauthenticatedServiceUri
    {
        get
        {
            if (!HasCredentials)
            {
                return ReadOnlyServiceUri;
            }

            return Service;
        }
    }

    /// <summary>
    /// Gets the configured <see cref="IFacetExtractor"/> for this instance.
    /// </summary>
    public IFacetExtractor FacetExtractor
    {
        get;

        private set;
    }

    /// <summary>
    /// Gets the fully qualified directories draft media may be read from when a draft is posted with
    /// <see cref="Drafts.DraftMediaPathValidation.Enforce"/>.
    /// </summary>
    /// <remarks>
    ///   <para>
    ///     This is taken from <see cref="BlueskyAgentOptions.DraftMediaRoots"/> when the agent is created. Entries which are empty,
    ///     or which cannot be resolved to a fully qualified path, are discarded.
    ///   </para>
    /// </remarks>
    public IReadOnlyList<string> DraftMediaRoots
    {
        get;

        private set;
    }

    private static ReadOnlyCollection<string> NormaliseDraftMediaRoots(BlueskyAgentOptions? options)
    {
        if (options is null || options.DraftMediaRoots.Count == 0)
        {
#pragma warning disable IDE0301 // ReadOnlyCollection has no collection builder on net8.0 or net9.0.
            return ReadOnlyCollection<string>.Empty;
#pragma warning restore IDE0301
        }

        List<string> normalisedRoots = [];

        foreach (string root in options.DraftMediaRoots.Where(root => !string.IsNullOrWhiteSpace(root)))
        {
            string normalisedRoot;

            try
            {
                normalisedRoot = Path.GetFullPath(root);
            }
            catch (ArgumentException)
            {
                // A root which cannot be resolved cannot contain anything, so discarding it fails closed.
                continue;
            }
            catch (PathTooLongException)
            {
                continue;
            }

            normalisedRoots.Add(normalisedRoot);
        }

        return normalisedRoots.AsReadOnly();
    }

    /// <summary>
    /// Creates a new <see cref="BlueskyAgentBuilder"/>.
    /// </summary>
    /// <returns>A new <see cref="BlueskyAgentBuilder"/></returns>
    public static new BlueskyAgentBuilder CreateBuilder() => BlueskyAgentBuilder.Create();

    /// <summary>
    /// Generates an <see cref="AtUri"/> from the <paramref name="uri"/>.
    /// This <see cref="AtUri"/> is very dependent on the Bluesky web client and its format is subject to change.
    /// </summary>
    /// <param name="uri">A URI from the Bluesky web client.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>An <see cref="AtUri"/> corresponding to the resource the Bluesky web client <paramref name="uri"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="uri"/> is in an unexpected format.</exception>
    /// <exception cref="HandleResolutionException">Thrown when the handle in <paramref name="uri"/> could not be resolved to a <see cref="AtProto.Did"/>.</exception>
    /// <remarks>
    /// <para>This method makes outgoing web requests to resolve the handle in a Bluesky <paramref name="uri"/> to a <see cref="AtProto.Did"/>.</para>
    /// </remarks>
    public async Task<AtUri> BuildAtUriFromBlueskyWebUri(Uri uri, CancellationToken cancellationToken = default)
    {
        // Bluesky web client URIs should be in the format
        // https://bsky.app/profile/<handle>/post/<rkey>/

        ArgumentNullException.ThrowIfNull(uri);

        if (uri.Scheme != "https")
        {
            throw new ArgumentException("Scheme is not https.");
        }

        if (uri.HostNameType != UriHostNameType.Dns || uri.Host != "bsky.app")
        {
            throw new ArgumentException($"{uri.Host} is not a known Bluesky web host.");
        }

        string[] pathComponents = uri.AbsolutePath.Split('/');

        if (pathComponents.Length != 5)
        {
            throw new ArgumentException($"{uri.AbsolutePath} does not have four components.");
        }

        if (pathComponents[1] != "profile")
        {
            throw new ArgumentException($"{uri.AbsolutePath} is not a profile path.");
        }

        if (pathComponents[3] != "post")
        {
            throw new ArgumentException($"{uri.AbsolutePath} is not a post path.");
        }

        if (!Handle.TryParse(pathComponents[2], out Handle? handle))
        {
            throw new ArgumentException($"{pathComponents[2]} is not a valid handle.");
        }

        Did? did = await ResolveHandle(handle, cancellationToken).ConfigureAwait(false) ?? throw new HandleResolutionException($"Handle resolution did not succeed.", handle: handle);
        string rkey = pathComponents[4];

        string rebuiltAtUri = $"at://{did}/app.bsky.feed.post/{rkey}";

        if (!AtUri.TryParse(rebuiltAtUri, out AtUri? atUri))
        {
            throw new ArgumentException($"AtUri could not be created from {rebuiltAtUri}.", nameof(uri));
        }
        else
        {
            return atUri;
        }
    }

    /// <summary>
    /// Generates an Bluesky Web URI from the specified <paramref name="atUri" />, if the <paramref name="atUri" /> is in the app.bsky.feed.post collection.
    /// This Uri is very dependent on the Bluesky web client and its format is subject to change.
    /// </summary>
    /// <param name="atUri">The <see cref="AtUri"/> to generate a web URI for.</param>
    /// <returns>A URI for the Bluesky Web Client which will display the record specified by the <paramref name="atUri"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="atUri"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="atUri"/> is in an unexpected format or collection.</exception>
    public static Uri BuildBlueskyPostUriFromAtUri(AtUri atUri)
    {
        ArgumentNullException.ThrowIfNull(atUri);

        if (atUri.Collection is null)
        {
            throw new ArgumentException($"{atUri} has no collection.", nameof(atUri));
        }

        if (atUri.Collection != CollectionNsid.Post)
        {
            throw new ArgumentException($"{atUri} collection is not {CollectionNsid.Post}.", nameof(atUri));
        }

        if (atUri.Repo is null)
        {
            throw new ArgumentException($"{atUri} has no repo.", nameof(atUri));
        }

        if (atUri.RecordKey is null)
        {
            throw new ArgumentException($"{atUri} has no recordKey.", nameof(atUri));
        }

        return new Uri($"https://bsky.app/profile/{atUri.Repo}/post/{atUri.RecordKey}");
    }

    /// <summary>
    /// Performs a reverse lookup on a <see cref="Did"/> and returns its handle.
    /// </summary>
    /// <param name="did">The <see cref="Did"/> to lookup.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="did"/> is <see langword="null"/>.</exception>
    public async Task<Handle?> LookupDid(Did did, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(did);

        AtProtoHttpResult<ProfileViewDetailed> result = await GetProfile(did, cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.Succeeded)
        {
            return result.Result.Handle;
        }
        else
        {
            return null;
        }
    }

}
