// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Owns a verified, short-lived space credential and its private proof-of-possession key.
/// </summary>
/// <remarks>
/// <para>Dispose this object when access is no longer needed. Expiration automatically destroys the private key.
/// Obtain a new credential by authorizing again; credentials are not automatically renewed or persisted.
/// A credential is usable across the repository hosts of its one space, independently of the account session.</para>
/// <para>After disposal, <see cref="IsDisposed"/> is the only readable property. Expiration does not dispose the credential.</para>
/// </remarks>
public sealed class SpaceCredential : IDisposable
{
#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private readonly SpaceAtUri _space;
    private readonly DateTimeOffset _expiresAt;
    private readonly TimeProvider _clock;
    private ECDsa? _key;
    private string? _token;
    private ITimer? _expiryTimer;
    private bool _expired;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="SpaceCredential"/> class and takes ownership of its proof key.</summary>
    internal SpaceCredential(
        SpaceAtUri space,
        Did keyId,
        string token,
        ECDsa key,
        DateTimeOffset issuedAt,
        DateTimeOffset expiresAt,
        string tokenId,
        TimestampIdentifier? spaceRev,
        TimeProvider clock)
    {
        _space = space;
        KeyId = keyId;
        IssuedAt = issuedAt;
        _expiresAt = expiresAt;
        TokenId = tokenId;
        SpaceRev = spaceRev;
        _clock = clock;
        _key = key;
        _token = token;
        _expiryTimer = clock.CreateTimer(
            callback: _ => Expire(),
            state: null,
            dueTime: Timeout.InfiniteTimeSpan,
            period: Timeout.InfiniteTimeSpan);
        TimeSpan remaining = expiresAt - clock.GetUtcNow();
        _expiryTimer.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Gets the space to which this credential grants access.</summary>
    /// <value>The exact space reference verified during authorization.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public SpaceAtUri Space => GetMetadata(_space);

    /// <summary>Gets the public P-256 key DID to which this credential is bound.</summary>
    /// <value>The public proof key's DID, not its private material.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public Did KeyId => GetMetadata(field);

    /// <summary>Gets the credential's verified issuance time.</summary>
    /// <value>The authority's signed issuance time.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public DateTimeOffset IssuedAt => GetMetadata(field);

    /// <summary>Gets the time at which the credential becomes unusable.</summary>
    /// <value>The authority's signed expiry time.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public DateTimeOffset ExpiresAt => GetMetadata(_expiresAt);

    /// <summary>Gets the identifier used by the authority for revocation.</summary>
    /// <value>The verified JWT identifier.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public string TokenId => GetMetadata(field);

    /// <summary>Gets the space revision returned during authorization, if one exists.</summary>
    /// <value>The authority's revision, or <see langword="null"/> when none was returned.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public TimestampIdentifier? SpaceRev => GetMetadata(field);

    /// <summary>Gets a value that indicates whether the credential has expired.</summary>
    /// <value><see langword="true"/> if expiry has occurred; otherwise, <see langword="false"/>.</value>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    public bool IsExpired
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _expired || _clock.GetUtcNow() >= _expiresAt;
            }
        }
    }

    /// <summary>Gets a value that indicates whether the credential has been disposed.</summary>
    /// <value><see langword="true"/> if the credential has been disposed; otherwise, <see langword="false"/>.</value>
    /// <remarks><para>Expiration does not dispose the credential. Another thread can dispose it after this value is read.</para></remarks>
    public bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _disposed;
            }
        }
    }

    /// <summary>Destroys the private key and releases the credential and expiry timer.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            DestroyKey();
        }
    }

    /// <summary>Signs a request with this credential and its exact repository audience.</summary>
    /// <param name="request">The request to receive the credential and signature headers.</param>
    /// <param name="space">The space to which the request applies.</param>
    /// <param name="audience">The DID of the repository or authority receiving the request.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> is not the credential's space.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired or a signature header is already present.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <remarks>
    /// <para>The proof covers the authorization and audience, not the method, URL or body. It can be replayed until the
    /// credential expires. The caller must protect the destination against SSRF and disable automatic redirects.</para>
    /// </remarks>
    public void SignRequest(HttpRequestMessage request, SpaceAtUri space, Did audience)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(audience);
        lock (_gate)
        {
            ValidateUse(space);
            if (request.Headers.Contains("Authorization") || request.Headers.Contains("Atproto-Space-Audience") ||
                request.Headers.Contains("Signature-Input") || request.Headers.Contains("Signature"))
            {
                throw new InvalidOperationException("The request already contains a credential or signature header.");
            }

            string authorization = "Atproto-Space-Credential " + _token;
            const string parameters = "(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"";
            string signatureBase = $"\"authorization\": {authorization}\n\"atproto-space-audience\": {audience}\n\"@signature-params\": {parameters}";
            byte[] signature = _key.SignData(
                Encoding.ASCII.GetBytes(signatureBase),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            request.Headers.Add("Authorization", authorization);
            request.Headers.Add("Atproto-Space-Audience", audience.Value);
            request.Headers.Add("Signature-Input", "sig=" + parameters);
            request.Headers.Add("Signature", "sig=:" + Convert.ToBase64String(signature) + ":");
        }
    }

    /// <summary>Rejects unusable credentials before initiating identity resolution or an HTTP operation.</summary>
    internal void EnsureUsable(SpaceAtUri space)
    {
        lock (_gate)
        {
            ValidateUse(space);
        }
    }

    /// <summary>Enforces disposal, expiration and exact scope while holding the lifecycle lock.</summary>
    [MemberNotNull(nameof(_key), nameof(_token))]
    private void ValidateUse(SpaceAtUri space)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_expired || _clock.GetUtcNow() >= _expiresAt || _key is null || _token is null)
        {
            _expired = true;
            DestroyKey();
            throw new InvalidOperationException("The space credential has expired. Authorize the space again.");
        }

        if (space != _space)
        {
            throw new ArgumentException("The credential belongs to another space.", nameof(space));
        }
    }

    /// <summary>Erases an expired proof key without making expiration look like explicit disposal.</summary>
    private void Expire()
    {
        lock (_gate)
        {
            _expired = true;
            DestroyKey();
        }
    }

    /// <summary>Returns metadata only while the credential is not disposed.</summary>
    /// <typeparam name="T">The type of the metadata.</typeparam>
    /// <param name="value">The metadata value.</param>
    /// <returns>The metadata value.</returns>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    private T GetMetadata<T>(T value)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return value;
        }
    }

    /// <summary>Releases all owned secret material while holding the lifecycle lock.</summary>
    private void DestroyKey()
    {
        _key?.Dispose();
        _key = null;
        _token = null;
        _expiryTimer?.Dispose();
        _expiryTimer = null;
    }
}
