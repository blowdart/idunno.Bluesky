namespace SidecarProto;

/// <summary>
/// Supplies plain <see cref="HttpClient"/>s without SSRF protection, so agents can reach the local dev stack on
/// loopback. Never use this outside a disposable local environment.
/// </summary>
internal sealed class LoopbackHttpClientFactory : IHttpClientFactory
{
    private static readonly SocketsHttpHandler s_handler = new() { AllowAutoRedirect = false };

    /// <summary>Gets the shared instance.</summary>
    public static LoopbackHttpClientFactory Instance { get; } = new();

    /// <inheritdoc/>
    public HttpClient CreateClient(string name) => new(s_handler, disposeHandler: false);
}
