// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;

namespace idunno.Bluesky.Labeler.Agent;

/// <summary>Builds a remote labeler client and its borrowed or owned AT Protocol agent.</summary>
public sealed class LabelerAgentBuilder
{
    private readonly AtProtoAgentBuilder _accountAgentBuilder = AtProtoAgentBuilder.Create();
    private AtProtoAgent? _accountAgent;
    private Did? _labelerDid;
    private Uri? _labelerService;
    private bool _allowUnencrypted;

    /// <summary>Initializes a new instance of the <see cref="LabelerAgentBuilder"/> class.</summary>
    private LabelerAgentBuilder()
    {
    }

    /// <summary>Creates a new labeler-agent builder.</summary>
    /// <returns>A builder with an owned default <see cref="AtProtoAgent"/> configuration.</returns>
    public static LabelerAgentBuilder Create() => new();

    /// <summary>Configures the labeler endpoint and issuer DID for issuance-scoped service authentication.</summary>
    /// <param name="service">The HTTPS origin of the labeler host.</param>
    /// <param name="labelerDid">The DID reported by the labeler host.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="labelerDid"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="service"/> is not a root HTTPS URI without credentials, query, or fragment.</exception>
    public LabelerAgentBuilder WithLabelerService(Uri service, Did labelerDid)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(labelerDid);
        if (!LabelerAgent.IsValidLabelerService(service, allowUnencrypted: false))
        {
            throw new ArgumentException("The labeler service must be a root HTTPS URI without credentials, query, or fragment.", nameof(service));
        }

        _labelerService = service;
        _labelerDid = labelerDid;
        _allowUnencrypted = false;
        return this;
    }

    /// <summary>
    /// Configures a labeler endpoint on a private network, such as a cloud provider's virtual private network, which may use unencrypted HTTP.
    /// </summary>
    /// <param name="service">The HTTP or HTTPS origin of the labeler host on the private network, using its IP address, such as <c>http://10.110.0.5:8080/</c>.</param>
    /// <param name="labelerDid">The DID reported by the labeler host.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> or <paramref name="labelerDid"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="service"/> is not a root HTTP or HTTPS URI with an IP address host and without credentials, query, or fragment.</exception>
    /// <remarks>
    /// <para>Over unencrypted HTTP, service tokens and label requests can be read or altered by anything on the network path. Use this
    /// only for a private network you control, and only when the labeler host lists that network in its
    /// <c>LabelerAdministration:PlainHttpIssuanceNetworks</c> setting; the host rejects unencrypted requests from anywhere else.</para>
    /// <para>Requests to the labeler use a separate SSRF-protected client that allows only this address, and doesn't follow redirects;
    /// the account agent's client, which still rejects private addresses, is used to obtain service tokens from the PDS.</para>
    /// </remarks>
    public LabelerAgentBuilder WithPrivateNetworkLabelerService(Uri service, Did labelerDid)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(labelerDid);
        if (!LabelerAgent.IsValidLabelerService(service, allowUnencrypted: true))
        {
            throw new ArgumentException("The labeler service must be a root HTTP or HTTPS URI with an IP address host, without credentials, query, or fragment.", nameof(service));
        }

        _labelerService = service;
        _labelerDid = labelerDid;
        _allowUnencrypted = true;
        return this;
    }

    /// <summary>Uses an existing authenticated agent without taking ownership of it.</summary>
    /// <param name="agent">The authenticated account agent.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="agent"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException"><paramref name="agent"/> has no active authenticated session.</exception>
    public LabelerAgentBuilder WithAccountAgent(AtProtoAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        if (!agent.HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        _accountAgent = agent;
        return this;
    }

    /// <summary>Configures the owned <see cref="AtProtoAgent"/> used by bots without an existing agent.</summary>
    /// <param name="configure">A callback that configures the owned account-agent builder.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <see langword="null"/>.</exception>
    public LabelerAgentBuilder ConfigureAccountAgent(Action<AtProtoAgentBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _accountAgent = null;
        configure(_accountAgentBuilder);
        return this;
    }

    /// <summary>Builds the configured labeler agent.</summary>
    /// <returns>A labeler client.</returns>
    /// <exception cref="InvalidOperationException">The labeler service has not been configured.</exception>
    /// <exception cref="AuthenticationRequiredException">A borrowed account agent is no longer authenticated.</exception>
    public LabelerAgent Build()
    {
        Uri service = _labelerService ?? throw new InvalidOperationException("Configure the labeler service before building the agent.");
        Did labelerDid = _labelerDid ?? throw new InvalidOperationException("Configure the labeler service before building the agent.");
        bool ownsAccountAgent = _accountAgent is null;
        AtProtoAgent accountAgent = _accountAgent ?? _accountAgentBuilder.Build();

        return new LabelerAgent(
            accountAgent,
            service,
            new AtProtoServiceReference(labelerDid, Audience.Issuance),
            ownsAccountAgent,
            _allowUnencrypted);
    }
}
