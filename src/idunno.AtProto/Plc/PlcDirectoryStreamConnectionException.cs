// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;

namespace idunno.AtProto.Plc;

/// <summary>Reports a PLC directory stream connection that ended without further recovery.</summary>
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Only the PLC stream creates this exception to carry transport diagnostics.")]
public sealed class PlcDirectoryStreamConnectionException : IOException
{
    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStreamConnectionException"/> class.</summary>
    /// <param name="status">The status reported by the server, if any.</param>
    /// <param name="reason">The untrusted reason reported by the server, if any.</param>
    /// <param name="innerException">The underlying transport error, if any.</param>
    internal PlcDirectoryStreamConnectionException(WebSocketCloseStatus? status, string? reason, Exception? innerException = null)
        : base("The PLC directory stream connection ended.", innerException)
    {
        CloseStatus = status;
        CloseReason = reason;
    }

    /// <summary>Gets the close status supplied by the server.</summary>
    /// <value>The WebSocket close status, or <see langword="null"/> when none was received.</value>
    public WebSocketCloseStatus? CloseStatus { get; }

    /// <summary>Gets the untrusted close reason supplied by the server.</summary>
    /// <value>The server's reason, such as <c>FutureCursor</c>, <c>OutdatedCursor</c>, or <c>ConsumerTooSlow</c>, or <see langword="null"/> when none was received.</value>
    public string? CloseReason { get; }
}
