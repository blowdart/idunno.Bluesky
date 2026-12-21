// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net;

using DnsClient;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.AtProto;

/// <summary>
/// Represents an atproto server and provides methods to send messages and receive responses from the server.
/// </summary>
public static partial class AtProtoServer
{
    /// <summary>
    /// The default maximum number of bytes read from a <c>/.well-known/atproto-did</c> response.
    /// </summary>
    public const int DefaultMaximumWellKnownResponseSize = 4096;

    internal const int DefaultMaximumHandleResolutionRedirects = 1;

    private static readonly AsyncLocal<Func<string, CancellationToken, Task<IReadOnlyList<string>>>?> s_dnsTextRecordResolver = new();

    /// <summary>
    /// Gets or sets the function used to read the text records for a host, replacing the DNS lookup <see cref="ResolveHandle(Handle, HttpClient, ILoggerFactory?, int, CancellationToken)"/>
    /// would otherwise perform. This exists so tests can resolve handles without depending on a working DNS server.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The value is held in an <see cref="AsyncLocal{T}"/>, so a resolver installed by a test flows into the work that
    ///   test starts and is invisible to tests running alongside it.
    /// </para>
    /// </remarks>
    internal static Func<string, CancellationToken, Task<IReadOnlyList<string>>>? DnsTextRecordResolver
    {
        get => s_dnsTextRecordResolver.Value;
        set => s_dnsTextRecordResolver.Value = value;
    }

    /// <summary>
    /// Resolves a handle (domain name) to a DID.
    /// </summary>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="handle"/> is empty or whitespace.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maximumWellKnownResponseSize"/> is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   The host a handle is resolved through is chosen by whoever owns the handle, so its response is untrusted and the
    ///   amount read from it is limited to <paramref name="maximumWellKnownResponseSize"/> bytes.
    /// </para>
    /// <para>The client must block non-public destinations at connection time, disable automatic redirects, and not send
    /// credentials or cookies. The resolver can follow a redirect to another HTTPS host.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static async Task<Did?> ResolveHandle(
        string handle,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = default,
        int maximumWellKnownResponseSize = DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(handle);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWellKnownResponseSize);

        return await ResolveHandle(new Handle(handle), httpClient, loggerFactory, maximumWellKnownResponseSize, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves a handle (domain name) to a DID.
    /// </summary>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="httpClient">An <see cref="HttpClient"/> to use when making a request.</param>
    /// <param name="loggerFactory">An instance of <see cref="ILoggerFactory"/> to use to create a logger.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from a <c>/.well-known/atproto-did</c> response.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="handle"/> is not a valid DNS name, or when <paramref name="maximumWellKnownResponseSize"/> is zero or negative.</exception>
    /// <remarks>
    /// <para>
    ///   The host a handle is resolved through is chosen by whoever owns the handle, so its response is untrusted and the
    ///   amount read from it is limited to <paramref name="maximumWellKnownResponseSize"/> bytes.
    /// </para>
    /// <para>The client must block non-public destinations at connection time, disable automatic redirects, and not send
    /// credentials or cookies. The resolver can follow a redirect to another HTTPS host.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overload with different first parameter type for convenience")]
    public static Task<Did?> ResolveHandle(
        Handle handle,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = default,
        int maximumWellKnownResponseSize = DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default) =>
        ResolveHandle(
            handle: handle,
            httpClient: httpClient,
            maximumHandleResolutionRedirects: DefaultMaximumHandleResolutionRedirects,
            loggerFactory: loggerFactory,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: cancellationToken);

    /// <summary>
    /// Resolves a handle to a DID, allowing a limited number of HTTPS redirects in the well-known lookup.
    /// </summary>
    /// <param name="maximumHandleResolutionRedirects">The maximum number of redirects to follow. Zero disables redirects.</param>
    /// <param name="handle">The handle to resolve.</param>
    /// <param name="httpClient">A client that blocks non-public destinations at connection time and does not send credentials or cookies or follow redirects automatically.</param>
    /// <param name="loggerFactory">An optional logger factory.</param>
    /// <param name="maximumWellKnownResponseSize">The maximum number of bytes to read from the well-known response.</param>
    /// <param name="cancellationToken">A token that can cancel the lookup.</param>
    /// <returns>A task whose result is the resolved DID, or <see langword="null"/> if resolution fails.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="handle"/> or <paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the handle is not a DNS name, the redirect limit is negative, or the response size is not positive.</exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Preserves existing overloads while allowing an explicit redirect limit.")]
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Catching all for logging purposes.")]
    public static async Task<Did?> ResolveHandle(
        int maximumHandleResolutionRedirects,
        Handle handle,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = default,
        int maximumWellKnownResponseSize = DefaultMaximumWellKnownResponseSize,
        CancellationToken cancellationToken = default)
    {
        Did? did = null;

        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumHandleResolutionRedirects);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWellKnownResponseSize);

        if (Uri.CheckHostName(handle.Value) != UriHostNameType.Dns)
        {
            throw new ArgumentOutOfRangeException(nameof(handle), "handle is not a valid DNS name.");
        }

        loggerFactory ??= NullLoggerFactory.Instance;
        ILogger logger = loggerFactory.CreateLogger(typeof(AtProtoServer));

        using (logger.BeginScope($"Resolving {handle}"))
        {
            // First try DNS lookup
            string didTxtRecordHost = $"_atproto.{handle}";
            const string didTextRecordPrefix = "did=";

            Logger.ResolvingHandleViaDNS(logger, handle, didTxtRecordHost);

            // Set when DNS gives an answer which is ambiguous rather than absent. The handle is then unresolvable, so
            // the well known fallback below is skipped as well, rather than letting the host the handle points at pick
            // which of the conflicting records wins.
            bool ambiguousDnsRecords = false;

            try
            {
                IReadOnlyList<string> textRecords = await QueryTextRecords(didTxtRecordHost, cancellationToken).ConfigureAwait(false);

                if (!cancellationToken.IsCancellationRequested)
                {
                    List<string> didTextRecords =
                        [.. textRecords
                            .Where(text => text.StartsWith(didTextRecordPrefix, StringComparison.InvariantCulture))
                            .Distinct(StringComparer.Ordinal)];

                    if (didTextRecords.Count > 1)
                    {
                        // The specification requires that a handle with more than one did text record is treated as unresolvable,
                        // rather than an arbitrary record being chosen. Records which agree with each other are removed by the
                        // Distinct() above, so reaching here means the records disagree.
                        ambiguousDnsRecords = true;
                        Logger.MultipleDidTextRecordsFound(logger, handle, didTxtRecordHost, didTextRecords.Count);
                    }
                    else if (didTextRecords.Count == 1)
                    {
                        if (Did.TryParse(didTextRecords[0][didTextRecordPrefix.Length..], out Did? didFromDns))
                        {
                            did = didFromDns;
                            Logger.ResolvedHandleToDidViaDNS(logger, handle, did);
                        }
                        else
                        {
                            Logger.DnsHandleResolutionParseFailed(logger, handle, didTxtRecordHost);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.ErrorResolvingHandleViaDNS(logger, handle, ex);
            }

            if (!cancellationToken.IsCancellationRequested && did is null && !ambiguousDnsRecords)
            {
                Uri didUri = new($"https://{handle}/.well-known/atproto-did");

                Logger.ResolvingHandleViaHttp(logger, handle, didUri);

                try
                {
                    for (int remainingRedirects = maximumHandleResolutionRedirects;
                        remainingRedirects >= 0 && !cancellationToken.IsCancellationRequested;
                        remainingRedirects--)
                    {
                        using HttpRequestMessage httpRequestMessage = new(HttpMethod.Get, didUri) { Headers = { Accept = { new("text/plain") } } };
                        // Read the response headers only, so an over-long body is rejected by the bounded read below
                        // rather than being buffered into memory in its entirety first.
                        using (HttpResponseMessage httpResponseMessage = await httpClient.SendAsync(httpRequestMessage, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                        {
                            if (remainingRedirects > 0 &&
                                httpResponseMessage.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect &&
                                httpResponseMessage.Headers.Location is { } location &&
                                Uri.TryCreate(didUri, location, out Uri? target) &&
                                target.Scheme == Uri.UriSchemeHttps && target.UserInfo.Length == 0 &&
                                httpClient.DefaultRequestHeaders.Authorization is null &&
                                httpClient.DefaultRequestHeaders.Host is null &&
                                !httpClient.DefaultRequestHeaders.Contains("Cookie") &&
                                !httpClient.DefaultRequestHeaders.Contains("Proxy-Authorization"))
                            {
                                didUri = target;
                                continue;
                            }

                            if (httpResponseMessage.IsSuccessStatusCode)
                            {
                                string? lookupResult = await HttpContentReader.ReadAsString(
                                    httpResponseMessage.Content,
                                    maximumWellKnownResponseSize,
                                    cancellationToken).ConfigureAwait(false);

                                if (lookupResult is null)
                                {
                                    Logger.HttpHandleResolutionResponseTooLarge(logger, handle, didUri, maximumWellKnownResponseSize);
                                }
                                else
                                {
                                    lookupResult = lookupResult.Trim();

                                    Logger.HttpHandleResolutionReturned(logger, handle, lookupResult);

                                    if (!string.IsNullOrEmpty(lookupResult))
                                    {
                                        if (Did.TryParse(lookupResult, out did))
                                        {
                                            Logger.ResolvedHandleToDidViaHttp(logger, handle, did);
                                        }
                                        else
                                        {
                                            Logger.HttpHandleResolutionParseFailed(logger, handle, didUri);
                                        }
                                    }
                                }
                            }
                            else
                            {
                                Logger.HttpHandleResolutionRequestFailed(logger, handle, didUri, httpResponseMessage.StatusCode);
                            }
                        }

                        break;
                    }
                }
                catch (Exception ex)
                {
                    Logger.ErrorResolvingHandleViaHttp(logger, handle, didUri, ex);
                }
            }
        }

        return did;
    }

    /// <summary>
    /// Reads the text records for <paramref name="host"/>, through <see cref="DnsTextRecordResolver"/> if one is installed,
    /// and through DNS if not.
    /// </summary>
    /// <param name="host">The host whose text records should be read.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    private static async Task<IReadOnlyList<string>> QueryTextRecords(string host, CancellationToken cancellationToken)
    {
        Func<string, CancellationToken, Task<IReadOnlyList<string>>>? resolver = DnsTextRecordResolver;

        if (resolver is not null)
        {
            return await resolver(host, cancellationToken).ConfigureAwait(false);
        }

        LookupClient lookupClient = new(new LookupClientOptions()
        {
            ContinueOnDnsError = true,
            ContinueOnEmptyResponse = true,
            ThrowDnsErrors = false,
            Timeout = TimeSpan.FromSeconds(15),
            UseCache = true
        });

        IDnsQueryResponse dnsLookupResult = await lookupClient.QueryAsync(host, QueryType.TXT, QueryClass.IN, cancellationToken).ConfigureAwait(false);

        if (dnsLookupResult.HasError)
        {
            return [];
        }

        return [.. dnsLookupResult.Answers.TxtRecords().SelectMany(textRecord => textRecord.Text)];
    }
}