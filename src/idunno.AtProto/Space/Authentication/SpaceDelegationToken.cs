// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Represents a verified, single-use user delegation to a space authority.</summary>
/// <remarks>
/// <para>Authorization consumes the token even if the request fails, because a transport failure cannot establish
/// whether the authority received it. Obtain another token before retrying. This token contains no membership grant.</para>
/// <para>The caller owns the token and should dispose it when no longer needed, including when authorization never
/// consumes it. Disposal releases the token reference but does not guarantee erasure of managed strings, revoke the
/// token, or cancel an authorization already in progress. After disposal, <see cref="IsDisposed"/> is the only readable property.</para>
/// </remarks>
public sealed class SpaceDelegationToken : IDisposable
{
#if NET9_0_OR_GREATER
    private readonly Lock _gate = new();
#else
    private readonly object _gate = new();
#endif
    private readonly SpaceAtUri _space;
    private readonly DateTimeOffset _expiresAt;
    private readonly TimeProvider _clock;
    private string? _token;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="SpaceDelegationToken"/> class with a verified token.</summary>
    internal SpaceDelegationToken(
        string token,
        SpaceAtUri space,
        Did issuer,
        DateTimeOffset expiresAt,
        TimeProvider clock)
    {
        _token = token;
        _space = space;
        Issuer = issuer;
        _expiresAt = expiresAt;
        _clock = clock;
    }

    /// <summary>Gets the space for which delegation was granted.</summary>
    /// <value>The verified target space reference.</value>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    public SpaceAtUri Space => GetMetadata(_space);

    /// <summary>Gets the DID of the user on whose behalf the application acts.</summary>
    /// <value>The verified delegation issuer.</value>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    public Did Issuer => GetMetadata(field);

    /// <summary>Gets the time at which the token becomes unusable.</summary>
    /// <value>The issuer's signed expiry time.</value>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    public DateTimeOffset ExpiresAt => GetMetadata(_expiresAt);

    /// <summary>Gets a value that indicates whether the token has expired.</summary>
    /// <value><see langword="true"/> if the expiry time has been reached; otherwise, <see langword="false"/>.</value>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    public bool IsExpired
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _clock.GetUtcNow() >= _expiresAt;
            }
        }
    }

    /// <summary>Gets a value that indicates whether the token secret has been consumed or released.</summary>
    /// <value><see langword="true"/> if the secret was consumed or released during an attempt to use an expired token;
    /// otherwise, <see langword="false"/>.</value>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    public bool IsUsed
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _token is null;
            }
        }
    }

    /// <summary>Gets a value that indicates whether the token has been disposed.</summary>
    /// <value><see langword="true"/> if the token has been disposed; otherwise, <see langword="false"/>.</value>
    /// <remarks><para>Consumption and expiration do not dispose the token. Another thread can dispose it after this value is read.</para></remarks>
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

    /// <summary>Consumes the token for a single handoff to another trusted process.</summary>
    /// <returns>The delegation JWT, which must be protected as a secret.</returns>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The token has expired or has already been consumed.</exception>
    /// <remarks>
    /// <para>The returned string cannot be erased by disposing this instance. Never log or persist it, send it to a
    /// browser, or retry an uncertain delivery. The receiver must verify it before use. This consumes only this
    /// instance; applications must prevent replay across imports, processes and deliveries.</para>
    /// </remarks>
    public string Export() => Consume(_space);

    /// <summary>Releases the token reference and prevents further use.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _token = null;
        }
    }

    /// <summary>Atomically consumes a live token after validating its exact target space.</summary>
    internal string Consume(SpaceAtUri space)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (space != _space)
            {
                throw new ArgumentException("The delegation token belongs to another space.", nameof(space));
            }

            if (_clock.GetUtcNow() >= _expiresAt)
            {
                _token = null;
                throw new InvalidOperationException("The delegation token has expired. Request another token.");
            }

            string token = _token ??
                throw new InvalidOperationException("The delegation token has already been used. Request another token.");
            _token = null;
            return token;
        }
    }

    /// <summary>Returns metadata only while the token is not disposed.</summary>
    /// <typeparam name="T">The type of the metadata.</typeparam>
    /// <param name="value">The metadata value.</param>
    /// <returns>The metadata value.</returns>
    /// <exception cref="ObjectDisposedException">The token has been disposed.</exception>
    private T GetMetadata<T>(T value)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return value;
        }
    }
}
