// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using Duende.IdentityModel.OidcClient;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Encapsulates state that is generated when a start URI is created and must be present for the response to be parsed.
/// </summary>
/// <remarks>
/// <para>
///   Protect this state from disclosure and tampering. Saved state from versions without identity binding cannot
///   be resumed and requires the login to be restarted.
/// </para>
/// </remarks>
public sealed class OAuthLoginState : IEquatable<OAuthLoginState>
{
    /// <summary>
    /// Gets the version of the identity-binding information held in this state.
    /// </summary>
    public int IdentityBindingVersion { get; init; }

    /// <summary>
    /// Gets whether the login was started with an account identifier or a server.
    /// </summary>
    public string? IdentityBindingKind { get; init; }

    /// <summary>
    /// Gets the account DID bound to an identifier-initiated login, or <see langword="null"/> for a server-initiated login.
    /// </summary>
    public string? ExpectedDid { get; init; }

    /// <summary>
    /// Gets the issuer bound to the authorization request.
    /// </summary>
    public string? ExpectedIssuer { get; init; }

    /// <summary>
    /// Gets the origin-bound DPoP nonces learned while preparing this login.
    /// </summary>
    public IReadOnlyDictionary<string, string> DPoPNonces
    {
        get;
        init
        {
            DPoPNonceStore nonces = new();
            nonces.Restore(value);
            field = nonces.Snapshot;
        }
    } = new Dictionary<string, string>();

    /// <summary>
    /// Gets the effective OAuth client identifier used to prepare this login, or <see langword="null"/> for older saved state.
    /// </summary>
    public string? OAuthClientId { get; init; }

    /// <summary>
    /// Gets the space-separated scopes requested for this login, or <see langword="null"/> for older saved state.
    /// </summary>
    public string? RequestedScope { get; init; }

    /// <summary>
    /// Gets the client signing key ID used to prepare this login, or <see langword="null"/> for public clients or older saved state.
    /// </summary>
    public string? ClientSigningKeyId { get; init; }

    /// <summary>
    /// Creates a new instance of <see cref="OAuthLoginState"/>.
    /// </summary>
    /// <param name="state">The state the needs to be hold between starting the authorize request and the response.</param>
    /// <param name="expectedAuthority">The expected authority that the access token should be issued for.</param>
    /// <param name="expectedService">The expected service that the access token should be issued for.</param>
    /// <param name="proofKey">The DPoP proof key which was used to sign the token request.</param>
    /// <param name="correlationId">The correlation identifier used in logging to tie requests and responses together.</param>
    /// <param name="extraProperties">Any extra properties to save in state.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="state"/> is <see langword="null"/>.</exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Existing constructor; only the service nullability has changed.")]
    public OAuthLoginState(
        AuthorizeState state,
        string expectedAuthority,
        string? expectedService,
        string proofKey,
        Guid correlationId,
        IDictionary<string, string>? extraProperties = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        StartUrl = state.StartUrl;
        State = state.State;
        CodeVerifier = state.CodeVerifier;
        RedirectUri = state.RedirectUri;

        Error = state.Error;
        ErrorDescription = state.ErrorDescription;

        ExpectedAuthority = expectedAuthority;
        ExpectedService = expectedService;
        ProofKey = proofKey;
        CorrelationId = correlationId;
        ExtraProperties = extraProperties;
    }


    /// <summary>
    /// Creates a new instance of <see cref="OAuthLoginState"/>.
    /// </summary>
    /// <param name="startUrl">The start URL for the authorization flow, if any.</param>
    /// <param name="state">The state for the authorization flow, if any.</param>
    /// <param name="codeVerifier">The code verifier for the authorization flow, if any.</param>
    /// <param name="redirectUri">The redirect URI for the authorization flow, if any.</param>
    /// <param name="error">The error state.</param>
    /// <param name="errorDescription">The error state description.</param>
    /// <param name="expectedAuthority">The expected authority that the access token should be issued for.</param>
    /// <param name="expectedService">The expected service that the access token should be issued for.</param>
    /// <param name="proofKey">The DPoP proof key which was used to sign the token request.</param>
    /// <param name="correlationId">The correlation identifier used in logging to tie requests and responses together.</param>
    /// <param name="extraProperties">Any extra properties to save in state.</param>
    [SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "Matching the Duende property")]
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Existing constructor; only the service nullability has changed.")]
    [JsonConstructor]
    public OAuthLoginState(
        string startUrl,
        string state,
        string codeVerifier,
        string redirectUri,
        string error,
        string errorDescription,
        string expectedAuthority,
        string? expectedService,
        string proofKey,
        Guid correlationId,
        IDictionary<string, string>? extraProperties = null)
    {
        StartUrl = startUrl;
        State = state;
        CodeVerifier = codeVerifier;
        RedirectUri = redirectUri;

        Error = error;
        ErrorDescription = errorDescription;

        ExpectedAuthority = expectedAuthority;
        ExpectedService = expectedService;
        ProofKey = proofKey;
        CorrelationId = correlationId;
        ExtraProperties = extraProperties;
    }

    /// <summary>
    /// Gets or sets the authority that the issued token should be issued from.
    /// </summary>
    [JsonInclude]
    public string ExpectedAuthority { get; set; }

    /// <summary>
    /// Gets or sets the PDS that the issued token should be issued for, or <see langword="null"/> when it is not known at the start of the login.
    /// </summary>
    [JsonInclude]
    public string? ExpectedService { get; set; }

    /// <summary>
    /// Gets or sets the DPoP proof key which was used to sign the token request.
    /// </summary>
    /// <remarks>
    /// <para>This is the private key for the login flow and must be protected accordingly.</para>
    /// </remarks>
    [JsonInclude]
    public string ProofKey { get; set; }

    /// <summary>
    /// Gets or sets the logging correlation ID.
    /// </summary>
    [JsonInclude]
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Gets or sets the start URL.
    /// </summary>
    /// <value>
    /// The start URL.
    /// </value>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Matching the Duende property")]
    public string? StartUrl { get; set; }

    /// <summary>
    /// Gets or sets the state.
    /// </summary>
    /// <value>
    /// The state.
    /// </value>
    public string State { get; set; }

    /// <summary>
    /// Gets or sets the code verifier.
    /// </summary>
    /// <value>
    /// The code verifier.
    /// </value>
    public string CodeVerifier { get; set; }

    /// <summary>
    /// Gets or sets the redirect URI.
    /// </summary>
    /// <value>
    /// The redirect URI.
    /// </value>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings", Justification = "Matching the Duende property")]
    public string RedirectUri { get; set; }

    /// <summary>
    /// Gets the error string, if any.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Gets the error description, if any.
    /// </summary>
    public string ErrorDescription { get; set; }

    /// <summary>
    /// Gets any extra properties for state.
    /// </summary>
    public IDictionary<string, string>? ExtraProperties { get; internal set; }

    /// <summary>
    /// Converts the <paramref name="state"/> to a JSON string.
    /// </summary>
    /// <param name="state">The <see cref="OAuthLoginState"/> to convert to json.</param>
    /// <returns>A string containing the <paramref name="state"/> as json.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="state"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>
    /// The returned json contains the <see cref="ProofKey"/> and the <see cref="CodeVerifier"/> and must be
    /// protected in transit and at rest.
    /// </para>
    /// </remarks>
    public static string ToJson(OAuthLoginState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return JsonSerializer.Serialize(state, typeof(OAuthLoginState), SourceGenerationContext.Default);
    }

    /// <summary>
    /// Converts the <paramref name="json"/> to an instance of <see cref="OAuthLoginState"/>.
    /// </summary>
    /// <param name="json">The json to convert.</param>
    /// <returns>An instance of <see cref="OAuthLoginState"/> deserialized from the supplied <paramref name="json"/> string.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="json"/> is <see langword="null"/> or white space.</exception>
    public static OAuthLoginState? FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize(json, typeof(OAuthLoginState), SourceGenerationContext.Default) as OAuthLoginState;
    }

    /// <summary>
    /// Converts this instance of <see cref="OAuthLoginState"/> to a JSON string.
    /// </summary>
    /// <returns>A string containing this instance of <see cref="OAuthLoginState"/> as json.</returns>
    /// <remarks>
    /// <para>
    /// The returned json contains the <see cref="ProofKey"/> and the <see cref="CodeVerifier"/> and must be
    /// protected in transit and at rest.
    /// </para>
    /// </remarks>
    public string ToJson()
    {
        return ToJson(this);
    }

    /// <summary>
    /// Gets the <see cref="AuthorizeState"/> for this instance.
    /// </summary>
    /// <returns>An instance of <see cref="AuthorizeState"/> representing this instance.</returns>
    public AuthorizeState ToAuthorizeState()
    {
        return new AuthorizeState()
        {
            StartUrl = StartUrl,
            State = State,
            CodeVerifier = CodeVerifier,
            RedirectUri = RedirectUri,
            Error = Error,
            ErrorDescription = ErrorDescription,
        };
    }

    /// <summary>
    /// Converts this instance of <see cref="OAuthLoginState"/> to a new instance of <see cref="AuthorizeState"/>.
    /// </summary>
    /// <param name="state">The <see cref="OAuthLoginState"/> to convert, or <see langword="null"/>.</param>
    /// <returns>An instance of <see cref="AuthorizeState"/> representing this instance, or <see langword="null"/> when <paramref name="state"/> is <see langword="null"/>.</returns>
    public static implicit operator AuthorizeState?(OAuthLoginState? state) => state?.ToAuthorizeState();

    /// <summary>
    /// Returns the hash code for this <see cref="OAuthLoginState"/>.
    /// </summary>
    /// <returns>The hash code for this <see cref="OAuthLoginState"/>.</returns>
    public override int GetHashCode()
    {
        HashCode hash = new();

        hash.Add(CodeVerifier, StringComparer.Ordinal);
        hash.Add(CorrelationId);
        hash.Add(RedirectUri, StringComparer.Ordinal);
        hash.Add(Error, StringComparer.Ordinal);
        hash.Add(ErrorDescription, StringComparer.Ordinal);
        hash.Add(ExpectedAuthority, StringComparer.Ordinal);
        hash.Add(ExpectedService, StringComparer.Ordinal);
        hash.Add(IdentityBindingVersion);
        hash.Add(IdentityBindingKind, StringComparer.Ordinal);
        hash.Add(ExpectedDid, StringComparer.Ordinal);
        hash.Add(ExpectedIssuer, StringComparer.Ordinal);
        hash.Add(ProofKey, StringComparer.Ordinal);
        hash.Add(StartUrl, StringComparer.Ordinal);
        hash.Add(State, StringComparer.Ordinal);
        hash.Add(OAuthClientId, StringComparer.Ordinal);
        hash.Add(RequestedScope, StringComparer.Ordinal);
        hash.Add(ClientSigningKeyId, StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> nonce in DPoPNonces.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            hash.Add(nonce.Key, StringComparer.Ordinal);
            hash.Add(nonce.Value, StringComparer.Ordinal);
        }

        // Equals() compares ExtraProperties by its contents, so the hash code must be calculated from
        // its contents too, rather than from the dictionary's reference based hash code.
        if (ExtraProperties is not null)
        {
            hash.Add(ExtraProperties.Count);

            foreach (KeyValuePair<string, string> extraProperty in ExtraProperties.OrderBy(kvp => kvp.Key, StringComparer.Ordinal))
            {
                hash.Add(extraProperty.Key, StringComparer.Ordinal);
                hash.Add(extraProperty.Value, StringComparer.Ordinal);
            }
        }

        return hash.ToHashCode();
    }

    /// <summary>
    /// Indicates where an object is equal to this <see cref="OAuthLoginState"/>."/>
    /// </summary>
    /// <param name="obj">An object to compare to this <see cref="OAuthLoginState"/>.</param>
    /// <returns>
    /// <see langword="true"/> if this <see cref="OAuthLoginState"/> and the specified <paramref name="obj"/>> refer to the same object,
    /// this OAuthLoginState and the specified obj are both the same type of object and those objects are equal,
    /// or if this OAuthLoginStat and the specified obj are both <see langword="null"/>, otherwise, <see langword="false"/>.
    /// </returns>
    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as OAuthLoginState);

    /// <summary>
    /// Indicates where this <see cref="OAuthLoginState"/> equals another."/>
    /// </summary>
    /// <param name="other">A <see cref="OAuthLoginState"/> or <see langword="null"/> to compare to this <see cref="OAuthLoginState"/>.</param>
    /// <returns>
    /// <see langword="true"/> if this <see cref="OAuthLoginState"/> and the specified <paramref name="other"/>> refer to the same object,
    /// this OAuthLoginState and the specified obj are both the same type of object and those objects are equal,
    /// or if this OAuthLoginState and the specified obj are both <see langword="null"/>, otherwise, <see langword="false"/>.
    /// </returns>
    public bool Equals([NotNullWhen(true)] OAuthLoginState? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (GetType() != other.GetType())
        {
            return false;
        }

        bool extraPropertiesComparisonResult = false;

        if (ExtraProperties is null && other.ExtraProperties is null)
        {
            extraPropertiesComparisonResult = true;
        }
        else if (ExtraProperties is null && other.ExtraProperties is not null)
        {
            extraPropertiesComparisonResult = false;
        }
        else if (ExtraProperties is not null && other.ExtraProperties is null)
        {
            extraPropertiesComparisonResult = false;
        }
        else if (ExtraProperties!.Count != other.ExtraProperties!.Count)
        {
            extraPropertiesComparisonResult = false;
        }
        else
        {
            extraPropertiesComparisonResult =
                ExtraProperties.OrderBy(kvp => kvp.Key, StringComparer.Ordinal).SequenceEqual(other.ExtraProperties.OrderBy(kvp => kvp.Key, StringComparer.Ordinal));
        }

        if (!extraPropertiesComparisonResult)
        {
            return false;
        }

        return string.Equals(CodeVerifier, other.CodeVerifier, StringComparison.Ordinal) &&
              CorrelationId == other.CorrelationId &&
              string.Equals(RedirectUri, other.RedirectUri, StringComparison.Ordinal) &&
              string.Equals(Error, other.Error, StringComparison.Ordinal) &&
              string.Equals(ErrorDescription, other.ErrorDescription, StringComparison.Ordinal) &&
              string.Equals(ExpectedAuthority, other.ExpectedAuthority, StringComparison.Ordinal) &&
              string.Equals(ExpectedService, other.ExpectedService, StringComparison.Ordinal) &&
              IdentityBindingVersion == other.IdentityBindingVersion &&
              string.Equals(IdentityBindingKind, other.IdentityBindingKind, StringComparison.Ordinal) &&
              string.Equals(ExpectedDid, other.ExpectedDid, StringComparison.Ordinal) &&
              string.Equals(ExpectedIssuer, other.ExpectedIssuer, StringComparison.Ordinal) &&
              string.Equals(ProofKey, other.ProofKey, StringComparison.Ordinal) &&
              string.Equals(StartUrl, other.StartUrl, StringComparison.Ordinal) &&
              string.Equals(State, other.State, StringComparison.Ordinal) &&
              string.Equals(OAuthClientId, other.OAuthClientId, StringComparison.Ordinal) &&
              string.Equals(RequestedScope, other.RequestedScope, StringComparison.Ordinal) &&
              string.Equals(ClientSigningKeyId, other.ClientSigningKeyId, StringComparison.Ordinal) &&
              DPoPNonces.OrderBy(entry => entry.Key, StringComparer.Ordinal).SequenceEqual(other.DPoPNonces.OrderBy(entry => entry.Key, StringComparer.Ordinal));
    }

    /// <summary>
    /// Determines whether two specified <see cref="OAuthLoginState"/>s the same value."/>
    /// </summary>
    /// <param name="lhs">The first <see cref="OAuthLoginState"/> to compare, or <see langword="null"/>.</param>
    /// <param name="rhs">The second <see cref="OAuthLoginState"/> to compare, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the value of <paramref name="lhs"/> is the same as the value of <paramref name="rhs" />; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(OAuthLoginState? lhs, OAuthLoginState? rhs)
    {
        if (lhs is null)
        {
            if (rhs is null)
            {
                return true;
            }

            return false;
        }

        return lhs.Equals(rhs);
    }

    /// <summary>
    /// Determines whether two specified <see cref="OAuthLoginState"/>s dot not have same value."/>
    /// </summary>
    /// <param name="lhs">The first <see cref="OAuthLoginState"/> to compare, or <see langword="null"/>.</param>
    /// <param name="rhs">The second <see cref="OAuthLoginState"/> to compare, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the value of <paramref name="lhs"/> is different to the value of <paramref name="rhs" />; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(OAuthLoginState? lhs, OAuthLoginState? rhs) => !(lhs == rhs);
}