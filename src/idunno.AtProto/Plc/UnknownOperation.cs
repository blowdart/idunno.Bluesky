// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Plc;

/// <summary>Represents an operation whose type the SDK does not recognize.</summary>
/// <remarks>
/// <para>Inspect <see cref="PlcOperation.RawJson"/> to handle operation types added after this SDK version.</para>
/// <para>The type and raw JSON are unsanitized and may contain control characters, terminal escape sequences, line breaks, or
/// bidirectional formatting characters. Escape or replace these before display or logging.</para>
/// </remarks>
public sealed class UnknownOperation : PlcOperation
{
    /// <summary>Initializes a new instance of the <see cref="UnknownOperation"/> class.</summary>
    /// <param name="type">The reported operation type, if any.</param>
    /// <param name="rawJson">The operation's original JSON.</param>
    internal UnknownOperation(string? type, string rawJson) : base(rawJson) => Type = type;

    /// <summary>Gets the reported operation type.</summary>
    /// <value>The untrusted <c>type</c> value, or <see langword="null"/> if it was missing or not a string.</value>
    public string? Type { get; }
}
