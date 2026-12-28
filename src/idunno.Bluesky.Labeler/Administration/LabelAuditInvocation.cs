// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.Labeler.Administration;

/// <summary>Tracks the label operation that is currently running, so its audit events can be linked together.</summary>
/// <remarks><para>Callers and services can be reused across many requests, and a tracking ID can be reused across
/// retries, so neither identifies one attempt. Each issuance entry point opens a scope instead, and storage records its
/// identifier on the permission checks and label decisions made while that scope is active. The value flows with the
/// asynchronous execution context, so concurrent operations never share one. It carries no authentication material.</para></remarks>
internal static class LabelAuditInvocation
{
    private static readonly AsyncLocal<string?> s_current = new();

    /// <summary>Gets the identifier of the running label operation, or <see langword="null"/> outside one.</summary>
    /// <value>A 32-character lowercase hexadecimal identifier, or <see langword="null"/>.</value>
    internal static string? Current => s_current.Value;

    /// <summary>Starts a new operation scope unless one is already running.</summary>
    /// <returns>A scope that restores the previous state when disposed.</returns>
    /// <remarks><para>A nested entry point, such as a retry made inside an operation, keeps the outer identifier so the
    /// whole operation is grouped as one request.</para></remarks>
    internal static Scope Begin()
    {
        string? previous = s_current.Value;
        if (previous is null)
        {
            s_current.Value = Guid.NewGuid().ToString("N");
        }

        return new Scope(previous);
    }

    /// <summary>Restores the identifier that was active before <see cref="Begin"/>.</summary>
    /// <param name="previous">The identifier to restore.</param>
    internal readonly struct Scope(string? previous) : IDisposable
    {
        /// <summary>Ends the scope.</summary>
        public void Dispose() => s_current.Value = previous;
    }
}
